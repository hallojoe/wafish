using System.Diagnostics;
using System.Net.Mail;
using System.Text.Json;
using Npgsql;

namespace Meetup.Services;

/// <summary>
/// Imports the selected catalog and serializes booking changes on the event row.
/// </summary>
/// <param name="data">The connection pool for this community.</param>
internal sealed class BookingStore(NpgsqlDataSource data)
{
    /// <summary>
    /// Imports Markdown metadata while preserving live schedules and reservations.
    /// </summary>
    /// <param name="path">The compiled catalog for this community.</param>
    internal async Task ImportAsync(string path)
    {
        await using var db = await data.OpenConnectionAsync();
        await using var tx = await db.BeginTransactionAsync();
        using var schema = new StreamReader(typeof(BookingStore).Assembly.GetManifestResourceStream("Meetup.Services.schema.sql")!);
        await Execute(db, await schema.ReadToEndAsync());
        using var catalog = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        foreach (var e in catalog.RootElement.EnumerateArray())
        {
            var id = e.GetProperty("id").GetString()!;
            var first = await Scalar(db, "SELECT count(*)=0 FROM events WHERE id=$1", id);
            var row = e.GetRawText();
            await Execute(db, """
                WITH entry AS (SELECT $1::jsonb AS j),
                config AS (SELECT j, ((coalesce((j->>'date')::date, coalesce((SELECT first_day FROM events WHERE id=j->>'id'),current_date)
                  + (j->>'dayOffset')::int) + (j->>'time')::time) AT TIME ZONE (j->>'timeZone')) AS starts FROM entry)
                INSERT INTO events(id,title,zone,venue,starts,deadline,capacity,waitlist,question,host)
                SELECT j->>'id',j->>'title',j->>'timeZone',j->>'venue',starts,
                  starts-make_interval(hours=>(j->>'deadlineHours')::int),(j->>'capacity')::int,
                  (j->>'waitlist')::boolean,j->>'question',j->>'host' FROM config
                ON CONFLICT(id) DO UPDATE SET title=excluded.title,zone=excluded.zone,venue=excluded.venue,
                  starts=excluded.starts,deadline=excluded.deadline,capacity=excluded.capacity,
                  waitlist=excluded.waitlist,question=excluded.question,host=excluded.host
                """, row);
            if ((bool)first!)
            {
                await Execute(db, """
                    INSERT INTO bookings(event,account,email,answer,status)
                    SELECT $1,'seed-'||i,'guest'||i||'@example.test','','confirmed'
                    FROM generate_series(1,$2) i
                    """, id, e.GetProperty("seededSeats").GetInt32());
            }

            if ((bool)(await Scalar(db, "SELECT coalesce(seats<0,false) FROM schedule WHERE id=$1", id))!)
            {
                throw new InvalidDataException($"Capacity is below existing attendance for {id}.");
            }

            await Promote(db, id);
        }

        var publishedIds = catalog.RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToArray();
        if (await Scalar(db, "SELECT event FROM bookings WHERE NOT (event=ANY($1)) LIMIT 1", (object)publishedIds) is string missing)
        {
            throw new InvalidDataException($"Keep the Markdown for booked event {missing}. Use host cancellation to close it.");
        }

        await Execute(db, "DELETE FROM events WHERE NOT (id=ANY($1))", (object)publishedIds);
        await tx.CommitAsync();
    }

    /// <summary>
    /// Returns the selected rows as a JSON array.
    /// </summary>
    /// <param name="sql">A sample-owned query.</param>
    /// <param name="args">The positional query parameters.</param>
    internal async Task<IResult> ListAsync(string sql, params object[] args)
    {
        await using var db = await data.OpenConnectionAsync();
        var rows = await Scalar(db, $"SELECT coalesce(json_agg(r),'[]')::text FROM ({sql}) r", args);
        return Results.Content((string)rows!, "application/json");
    }

    /// <summary>
    /// Reserves a seat or adds an explicitly requested waitlist entry.
    /// </summary>
    /// <param name="id">The published event ID.</param>
    /// <param name="account">The authenticated website account.</param>
    /// <param name="signup">The submitted registration details.</param>
    internal async Task<IResult> BookAsync(string id, string account, Signup signup)
    {
        if (signup.Email is not { Length: > 0 and <= 254 } || !MailAddress.TryCreate(signup.Email, out var email) ||
            email.Address != signup.Email || signup.Answer?.Length > 500)
        {
            return Results.BadRequest("Enter a contact email and an answer under 501 characters.");
        }

        return await Change(id, async db =>
        {
            var existing = await Scalar(db, "SELECT status FROM bookings WHERE event=$1 AND account=$2", id, account);
            if (existing != null)
            {
                return Results.Ok(new { status = existing });
            }

            var status = await Scalar(db, """
                SELECT CASE WHEN seats>0 THEN 'confirmed' WHEN waitlist AND $2 THEN 'waiting' END
                FROM schedule WHERE id=$1 AND capacity IS NOT NULL AND deadline>clock_timestamp() AND NOT cancelled
                """, id, signup.JoinWaitlist);
            if (status is not string state)
            {
                return Results.Conflict("Registration closed or no seat available.");
            }

            await Execute(db, "INSERT INTO bookings(event,account,email,answer,status) VALUES($1,$2,$3,$4,$5)",
                id, account, email.Address, signup.Answer ?? "", state);
            await Notify(db, id, account, state == "waiting" ? "Waitlist entry" : "Booking confirmed");
            return Results.Ok(new { status = state });
        });
    }

    /// <summary>
    /// Withdraws a reservation and offers the seat to the first waiting attendee.
    /// </summary>
    /// <param name="id">The published event ID.</param>
    /// <param name="account">The authenticated website account.</param>
    internal Task<IResult> LeaveAsync(string id, string account) => Change(id, async db =>
    {
        await Notify(db, id, account, "Reservation withdrawn");
        var status = await Scalar(db, "DELETE FROM bookings WHERE event=$1 AND account=$2 RETURNING status", id, account);
        if (status as string == "confirmed")
        {
            await Promote(db, id);
        }

        return Results.NoContent();
    });

    /// <summary>
    /// Saves an assigned host’s schedule change and queues attendee notifications.
    /// </summary>
    /// <param name="id">The published event ID.</param>
    /// <param name="host">The verified host assignment.</param>
    /// <param name="change">The requested event change.</param>
    internal Task<IResult> UpdateAsync(string id, string host, EventChange change) => Change(id, async db =>
    {
        if ((await Scalar(db, "SELECT host FROM events WHERE id=$1", id)) as string != host)
        {
            return Results.Forbid();
        }

        if ((bool)(await Scalar(db, "SELECT cancelled FROM events WHERE id=$1", id))!)
        {
            return change.Cancel ? Results.NoContent() : Results.Conflict("Event cancelled.");
        }

        if (change.Cancel)
        {
            await Execute(db, "UPDATE events SET cancelled=true WHERE id=$1", id);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(change.Venue) || change.Venue.Length > 200 ||
                change.Starts is null || change.Deadline is null || change.Deadline > change.Starts)
            {
                return Results.BadRequest("Enter a venue, start, and valid deadline.");
            }

            var changed = await Execute(db, """
                UPDATE events SET new_venue=$2,new_start=$3,new_deadline=$4 WHERE id=$1
                AND (coalesce(new_venue,venue),coalesce(new_start,starts),coalesce(new_deadline,deadline))
                IS DISTINCT FROM ($2,$3,$4)
                """, id, change.Venue.Trim(), change.Starts.Value.UtcDateTime, change.Deadline.Value.UtcDateTime);
            if (changed == 0)
            {
                return Results.NoContent();
            }
        }

        await Notify(db, id, "", change.Cancel ? "Event cancelled" : "Event updated");
        if (!change.Cancel)
        {
            await Promote(db, id);
        }

        return Results.NoContent();
    });

    /// <summary>
    /// Locks the event until its booking and notification changes commit.
    /// </summary>
    /// <param name="id">The published event ID.</param>
    /// <param name="apply">The mutation that runs under the event lock.</param>
    private async Task<IResult> Change(string id, Func<NpgsqlConnection, Task<IResult>> apply)
    {
        await using var db = await data.OpenConnectionAsync();
        await using var tx = await db.BeginTransactionAsync();
        if (await Scalar(db, "SELECT id FROM events WHERE id=$1 FOR UPDATE", id) == null)
        {
            return Results.NotFound();
        }

        var result = await apply(db);
        await tx.CommitAsync();
        return result;
    }

    /// <summary>
    /// Fills available seats in ticket order before registration closes.
    /// </summary>
    /// <param name="db">The connection holding the event lock.</param>
    /// <param name="id">The published event ID.</param>
    private static async Task Promote(NpgsqlConnection db, string id)
    {
        var available = await Scalar(db, """
            SELECT seats FROM schedule WHERE id=$1 AND NOT cancelled AND deadline>clock_timestamp()
            """, id);
        if (available is not long seats || seats <= 0)
        {
            return;
        }

        await using var cmd = Command(db, """
            UPDATE bookings SET status='confirmed' WHERE ticket IN
              (SELECT ticket FROM bookings WHERE event=$1 AND status='waiting' ORDER BY ticket LIMIT $2)
            RETURNING account
            """, id, seats);
        var accounts = new List<string>();
        await using (var rows = await cmd.ExecuteReaderAsync())
        {
            while (await rows.ReadAsync())
            {
                accounts.Add(rows.GetString(0));
            }
        }

        foreach (var account in accounts)
        {
            await Notify(db, id, account, "A seat opened. Your booking is confirmed");
        }
    }

    /// <summary>
    /// Queues a message using the effective schedule and originating trace.
    /// </summary>
    /// <param name="db">The current transaction connection.</param>
    /// <param name="id">The published event ID.</param>
    /// <param name="account">The recipient account, or an empty string for all attendees.</param>
    /// <param name="subject">The notification subject.</param>
    private static Task<int> Notify(NpgsqlConnection db, string id, string account, string subject) =>
        Execute(db, """
            INSERT INTO messages(email,subject,body,trace)
            SELECT email,$3||' - '||title,concat(title,E'\n',venue,E'\n', starts AT TIME ZONE zone,' ',zone),$4
            FROM bookings JOIN schedule ON event=id WHERE id=$1 AND ($2='' OR account=$2)
            """, id, account, subject, Activity.Current?.Id ?? "");

    /// <summary>
    /// Creates a parameterized PostgreSQL command.
    /// </summary>
    /// <param name="db">The active connection.</param>
    /// <param name="sql">The command text.</param>
    /// <param name="args">The positional parameters.</param>
    internal static NpgsqlCommand Command(NpgsqlConnection db, string sql, params object[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var arg in args)
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        return cmd;
    }

    /// <summary>
    /// Runs a database command and returns its affected row count.
    /// </summary>
    /// <param name="db">The active connection.</param>
    /// <param name="sql">The command text.</param>
    /// <param name="args">The positional parameters.</param>
    internal static async Task<int> Execute(NpgsqlConnection db, string sql, params object[] args)
    {
        await using var cmd = Command(db, sql, args);
        return await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Reads the first value returned by a database command.
    /// </summary>
    /// <param name="db">The active connection.</param>
    /// <param name="sql">The command text.</param>
    /// <param name="args">The positional parameters.</param>
    internal static async Task<object?> Scalar(NpgsqlConnection db, string sql, params object[] args)
    {
        await using var cmd = Command(db, sql, args);
        return await cmd.ExecuteScalarAsync();
    }
}

/// <summary>
/// Carries contact details and explicit consent to automatic waitlist promotion.
/// </summary>
internal sealed record Signup(string? Email, string? Answer, bool JoinWaitlist);

/// <summary>
/// Supplies a host schedule override or cancellation.
/// </summary>
internal sealed record EventChange(string? Venue, DateTimeOffset? Starts, DateTimeOffset? Deadline, bool Cancel);

using System.Diagnostics;
using System.Net.Http.Json;
using Npgsql;

namespace Meetup.Services;

/// <summary>
/// Delivers committed notifications to Wafish Messaging with bounded retry delays.
/// </summary>
internal sealed class MessageWorker(NpgsqlDataSource data, IHttpClientFactory clients, ILogger<MessageWorker> logger) : BackgroundService
{
    private static readonly ActivitySource Source = new("Meetup");

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await DeliverAsync(stoppingToken))
                {
                    continue;
                }
            }
            catch (NpgsqlException) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Message storage unavailable");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    /// <summary>
    /// Claims one pending message and records its delivery or next retry.
    /// </summary>
    /// <param name="ct">The service shutdown signal.</param>
    private async Task<bool> DeliverAsync(CancellationToken ct)
    {
        await using var db = await data.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var cmd = BookingStore.Command(db, """
            SELECT id,email,subject,body,trace FROM messages WHERE delivered IS NULL AND due<=now()
            ORDER BY id FOR UPDATE SKIP LOCKED LIMIT 1
            """);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct))
        {
            return false;
        }

        var id = row.GetInt64(0);
        var message = new
        {
            Template = "booking.notification",
            Recipient = row.GetString(1),
            Locale = "en",
            Variables = new { subject = row.GetString(2), details = row.GetString(3) },
            IdempotencyKey = "meetup-notification-" + id
        };
        using var activity = Source.StartActivity("Deliver meetup email", ActivityKind.Consumer, row.GetString(4));
        await row.CloseAsync();
        try
        {
            using var client = clients.CreateClient("messaging");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await client.PostAsJsonAsync("/_wafish/messaging/transactional/", message, timeout.Token);
            response.EnsureSuccessStatusCode();
            await BookingStore.Execute(db, "UPDATE messages SET attempts=attempts+1,delivered=now() WHERE id=$1", id);
            logger.LogInformation("Submitted message {MessageId}", id);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
        {
            await BookingStore.Execute(db, """
                UPDATE messages SET due=now()+make_interval(secs=>power(2,least(attempts+1,8))),
                attempts=attempts+1 WHERE id=$1
                """, id);
            activity?.SetStatus(ActivityStatusCode.Error);
            logger.LogWarning("Deferred message {MessageId}", id);
        }

        await tx.CommitAsync(ct);
        return true;
    }
}

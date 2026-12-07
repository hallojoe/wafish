using System.Text.Json;

namespace Wafish.Messaging;

/// <summary>
/// Holds the immutable SMTP inputs for one recipient.
/// </summary>
/// <param name="Id">The durable operation identifier.</param>
/// <param name="Site">The canonical website origin.</param>
/// <param name="Purpose">The policy or action used for this operation.</param>
/// <param name="Recipient">The destination mailbox.</param>
/// <param name="Provider">The frozen SMTP sender profile.</param>
/// <param name="Content">The email subject and bodies.</param>
/// <param name="State">The delivery outcome.</param>
/// <param name="UnsubscribeUrl">The recipient-specific HTTPS unsubscribe link.</param>
public sealed record EmailDelivery(Guid Id, string Site, MessagePurpose Purpose, string Recipient, EmailProvider Provider, EmailContent Content, string State, string? UnsubscribeUrl);

/// <summary>
/// Lists pending work and records business outcomes reported by the delivery adapter.
/// </summary>
/// <param name="store">The website messaging store.</param>
public sealed class MessagingDeliveryStore(MessagingStore store)
{
    /// <summary>
    /// Reads a bounded batch of due outbox entries for one worker group.
    /// </summary>
    /// <param name="purpose">The policy or action used for this operation.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<IReadOnlyList<PendingMessage>> PendingAsync(MessagePurpose purpose, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var query = MessagingStore.Command(db, null, """
            SELECT o.id,o.ticket FROM messaging_outbox o JOIN messaging_deliveries d ON d.id=o.id
            WHERE o.due<=unixepoch() AND d.purpose=$p0 ORDER BY o.due,o.id LIMIT 100
            """, purpose.ToString());
        using var reader = await query.ExecuteReaderAsync(ct);
        var ids = new List<PendingMessage>();
        while (await reader.ReadAsync(ct))
        {
            ids.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1))));
        }
        return ids;
    }

    /// <summary>
    /// Removes the outbox entry only when its publication ticket still matches.
    /// </summary>
    /// <param name="message">The delivery and its publication ticket.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task PublishedAsync(PendingMessage message, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var command = MessagingStore.Command(db, null, "DELETE FROM messaging_outbox WHERE id=$p0 AND ticket=$p1", message.Id.ToString("N"), message.Ticket.ToString("N"));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Reads the frozen delivery and its latest recorded outcome.
    /// </summary>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<EmailDelivery?> ReadAsync(Guid id, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var query = MessagingStore.Command(db, null, """
            SELECT site,purpose,recipient,profile,subject,plain,html,state,(SELECT unsubscribe FROM messaging_audience WHERE delivery=id) FROM messaging_deliveries WHERE id=$p0
            """, id.ToString("N"));
        using var reader = await query.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        return new(id, reader.GetString(0), Enum.Parse<MessagePurpose>(reader.GetString(1)), reader.GetString(2),
            JsonSerializer.Deserialize<EmailProvider>(reader.GetString(3), EmailTemplates.Json)!,
            new(reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)), reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8));
    }

    /// <summary>
    /// Claims the submission after checking current suppression, audience membership, and cancellation.
    /// </summary>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<bool> BeginSendAsync(Guid id, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        using var cmd = MessagingStore.Command(db, tx, """
            UPDATE messaging_deliveries AS d SET state=CASE
              WHEN EXISTS(SELECT 1 FROM messaging_suppression s WHERE s.site=d.site AND s.email=d.recipient
                AND (s.reason!='complaint' OR d.purpose='Subscription')) THEN 'suppressed'
              WHEN d.purpose='Subscription' AND NOT EXISTS(
                SELECT 1 FROM messaging_audience a JOIN messaging_campaigns c ON c.id=a.campaign
                JOIN messaging_contacts p ON p.site=c.site AND p.email=a.recipient
                WHERE a.delivery=d.id AND c.cancelled=0 AND p.opted_out=0 AND EXISTS(
                  SELECT 1 FROM messaging_members m WHERE m.site=c.site AND m.email=a.recipient
                  AND m.list IN (SELECT value FROM json_each(c.lists)))) THEN 'suppressed'
              ELSE 'sending' END WHERE id=$p0 AND state IN ('queued','sending') RETURNING state
            """, id.ToString("N"));
        var result = await cmd.ExecuteScalarAsync(ct) as string;
        tx.Commit();
        return result == "sending";
    }

    /// <summary>
    /// Reserves a per-website SMTP slot across workers sharing the business store.
    /// </summary>
    /// <param name="delivery">The immutable delivery to submit.</param>
    /// <param name="rate">The maximum submissions per second.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task WaitForCapacityAsync(EmailDelivery delivery, int rate, CancellationToken ct)
    {
        long wait;
        using (var db = await store.OpenAsync(ct))
        using (var command = MessagingStore.Command(db, null, """
            INSERT INTO messaging_pacing(site,purpose,next_slot) VALUES($p0,$p1,$p2+$p3)
            ON CONFLICT(site,purpose) DO UPDATE SET next_slot=max(next_slot,$p2)+$p3 RETURNING next_slot-$p3-$p2
            """, delivery.Site, delivery.Purpose.ToString(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), (1000 + rate - 1) / rate))
        {
            wait = (long)(await command.ExecuteScalarAsync(ct))!;
        }
        if (wait > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(wait), ct);
        }
    }

    /// <summary>
    /// Commits the operator decision before changing the external journal.
    /// </summary>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="attempt">The recipient journal attempt identifier.</param>
    /// <param name="accepted">Whether the provider confirmed acceptance.</param>
    /// <param name="actor">The authenticated operator.</param>
    /// <param name="evidence">The recorded evidence for this change.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task RecordDecisionAsync(Guid id, string attempt, bool accepted, string actor, string evidence, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        using var record = MessagingStore.Command(db, tx, """
            INSERT INTO messaging_reviews(delivery,attempt,decision,actor,evidence)
            SELECT id,$p1,$p2,$p3,$p4 FROM messaging_deliveries WHERE id=$p0 AND state='uncertain'
            ON CONFLICT(delivery,attempt) DO NOTHING;
            SELECT decision FROM messaging_reviews WHERE delivery=$p0 AND attempt=$p1
            """, id.ToString("N"), attempt, accepted ? "accepted" : "retry", actor, evidence);
        if (await record.ExecuteScalarAsync(ct) as string != (accepted ? "accepted" : "retry"))
        {
            throw new MessagingConflictException();
        }
        tx.Commit();
    }

    /// <summary>
    /// Applies a recorded decision and publishes a new ticket when retry is approved.
    /// </summary>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="attempt">The recipient journal attempt identifier.</param>
    /// <param name="accepted">Whether the provider confirmed acceptance.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task FinishDecisionAsync(Guid id, string attempt, bool accepted, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        using var finish = MessagingStore.Command(db, tx, """
            UPDATE messaging_reviews SET completed=1 WHERE delivery=$p0 AND attempt=$p1 AND completed=0
            """, id.ToString("N"), attempt);
        if (await finish.ExecuteNonQueryAsync(ct) == 1)
        {
            using var change = MessagingStore.Command(db, tx, """
                UPDATE messaging_deliveries SET state=$p1 WHERE id=$p0 AND state='uncertain';
                INSERT INTO messaging_outbox(id) SELECT id FROM messaging_deliveries WHERE id=$p0 AND state='queued'
                ON CONFLICT(id) DO UPDATE SET ticket=excluded.ticket,due=excluded.due;
                """, id.ToString("N"), accepted ? "accepted" : "queued");
            await change.ExecuteNonQueryAsync(ct);
        }
        tx.Commit();
    }

    /// <summary>
    /// Records the transport outcome while protecting terminal delivery states.
    /// </summary>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="state">The delivery outcome.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task RecordAsync(Guid id, string state, CancellationToken ct)
    {
        if (state is not ("accepted" or "rejected" or "uncertain" or "failed"))
        {
            throw new ArgumentException("Unknown delivery outcome.");
        }
        using var db = await store.OpenAsync(ct);
        using var save = MessagingStore.Command(db, null, """
            UPDATE messaging_deliveries SET state=$p1 WHERE id=$p0 AND state IN ('queued','sending','uncertain')
            """, id.ToString("N"), state);
        await save.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>
/// Identifies one generation of queue publication for a durable business delivery.
/// </summary>
/// <param name="Id">The durable operation identifier.</param>
/// <param name="Ticket">The generation of queue publication.</param>
public sealed record PendingMessage(Guid Id, Guid Ticket);

/// <summary>
/// Reconciles an uncertain SMTP attempt against independently verified evidence.
/// </summary>
public interface IMessagingReconciliation
{
    /// <summary>
    /// Looks up the protected SMTP attempt for an authorized website delivery.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    Task<string?> AttemptAsync(string website, Guid id, CancellationToken ct);
    /// <summary>
    /// Applies an operator decision using the supplied attempt and independent evidence.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="attempt">The recipient journal attempt identifier.</param>
    /// <param name="accepted">Whether the provider confirmed acceptance.</param>
    /// <param name="evidence">The recorded evidence for this change.</param>
    /// <param name="actor">The authenticated operator.</param>
    /// <param name="ct">The operation cancellation token.</param>
    Task ResolveAsync(string website, Guid id, string attempt, bool accepted, string evidence, string actor, CancellationToken ct);
}

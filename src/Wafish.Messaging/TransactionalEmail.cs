using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Wafish.Messaging;

/// <summary>
/// Requests a transactional delivery with a caller-owned retry key.
/// </summary>
/// <param name="Template">The website template key.</param>
/// <param name="Recipient">The destination mailbox.</param>
/// <param name="Locale">The template language tag.</param>
/// <param name="Variables">The named template substitutions.</param>
/// <param name="IdempotencyKey">The application retry key.</param>
public sealed record EmailRequest(string Template, string Recipient, string Locale, Dictionary<string, string> Variables, string IdempotencyKey);

/// <summary>
/// Identifies a delivery in website-scoped history.
/// </summary>
/// <param name="Id">The durable operation identifier.</param>
/// <param name="State">The delivery outcome.</param>
public sealed record DeliveryReceipt(Guid Id, string State);

/// <summary>
/// Indicates reuse of a caller key for different input.
/// </summary>
public sealed class MessagingConflictException() : Exception("The idempotency key already identifies a different message.");

/// <summary>
/// Atomically records immutable deliveries and the work needed to publish them.
/// </summary>
/// <param name="store">The messaging business store.</param>
public sealed class TransactionalEmail(MessagingStore store)
{
    /// <summary>
    /// Accepts a request from an authorized application. Repeated inputs return the original receipt.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="client">The trusted application identifier.</param>
    /// <param name="request">The inputs for this operation.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<DeliveryReceipt> SubmitAsync(string website, string client, EmailRequest request, CancellationToken ct = default)
    {
        var site = store.Site(website);
        if (!site.Clients.TryGetValue(client, out var permission) || !permission.Templates.Contains(request.Template, StringComparer.Ordinal))
        {
            throw new UnauthorizedAccessException();
        }

        if (!EmailTemplates.Mailbox(request.Recipient) || request.IdempotencyKey is not { Length: > 0 and <= 200 } ||
            request.IdempotencyKey.Any(char.IsControl) || request.Variables is null || request.Variables.Count > 64 ||
            request.Variables.Any(entry => !MessagingRules.Key(entry.Key) || entry.Value is null || entry.Value.Length > 16000))
        {
            throw new ArgumentException("Invalid transactional request.");
        }

        var locale = EmailTemplates.Locale(request.Locale);
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.Template,
            request.Recipient,
            locale,
            Variables = request.Variables.OrderBy(entry => entry.Key, StringComparer.Ordinal)
        })));

        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        using (var existing = MessagingStore.Command(db, tx, """
            SELECT id,state,fingerprint FROM messaging_deliveries WHERE site=$p0 AND client=$p1 AND request_key=$p2
            """, site.Origin, client, request.IdempotencyKey))
        using (var row = await existing.ExecuteReaderAsync(ct))
        {
            if (await row.ReadAsync(ct))
            {
                if (row.GetString(2) != fingerprint)
                {
                    throw new MessagingConflictException();
                }
                return new(Guid.Parse(row.GetString(0)), row.GetString(1));
            }
        }

        var preview = await EmailTemplates.RenderAsync(db, tx, site.Origin, request.Template, locale, request.Variables, ct);
        var id = await InsertAsync(db, tx, site.Origin, client, request.IdempotencyKey, fingerprint, MessagePurpose.Transactional,
            request.Recipient, request.Template, preview, ct);
        tx.Commit();
        return new(id, "queued");
    }

    /// <summary>
    /// Writes a frozen delivery and its outbox entry in the caller’s transaction.
    /// </summary>
    /// <param name="db">The open business database connection.</param>
    /// <param name="tx">The business transaction.</param>
    /// <param name="site">The canonical website origin.</param>
    /// <param name="client">The trusted application identifier.</param>
    /// <param name="key">The operation key.</param>
    /// <param name="fingerprint">The digest of the immutable request.</param>
    /// <param name="purpose">The policy or action used for this operation.</param>
    /// <param name="recipient">The destination mailbox.</param>
    /// <param name="template">The website template key.</param>
    /// <param name="preview">The rendered immutable template version.</param>
    /// <param name="ct">The operation cancellation token.</param>
    internal static async Task<Guid> InsertAsync(SqliteConnection db, SqliteTransaction tx, string site, string client,
        string key, string fingerprint, MessagePurpose purpose, string recipient, string template, EmailPreview preview, CancellationToken ct)
    {
        using var profile = MessagingStore.Command(db, tx, "SELECT profile FROM messaging_providers WHERE site=$p0 AND purpose=$p1", site, purpose.ToString());
        var snapshot = await profile.ExecuteScalarAsync(ct) as string ?? throw new InvalidOperationException("Configure the website sender first.");
        var id = Guid.NewGuid();
        using var save = MessagingStore.Command(db, tx, """
            INSERT INTO messaging_deliveries(id,site,client,request_key,fingerprint,purpose,recipient,template,version,profile,subject,plain,html)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,$p11,$p12);
            INSERT INTO messaging_outbox(id) VALUES($p0);
            """, id.ToString("N"), site, client, key, fingerprint, purpose.ToString(), recipient, template, preview.Version, snapshot,
            preview.Content.Subject, preview.Content.Text, preview.Content.Html);
        await save.ExecuteNonQueryAsync(ct);
        return id;
    }

    /// <summary>
    /// Returns delivery status only within the originating website and client.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="client">The trusted application identifier.</param>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<DeliveryReceipt?> StatusAsync(string website, string client, Guid id, CancellationToken ct = default)
    {
        using var db = await store.OpenAsync(ct);
        using var query = MessagingStore.Command(db, null, "SELECT state FROM messaging_deliveries WHERE site=$p0 AND client=$p1 AND id=$p2",
            store.Site(website).Origin, client, id.ToString("N"));
        return await query.ExecuteScalarAsync(ct) is string state ? new(id, state) : null;
    }
}

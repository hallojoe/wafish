using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Wafish.Messaging;

/// <summary>
/// Shows a recent delivery without exposing its contents or sender credentials.
/// </summary>
/// <param name="Id">The delivery identifier.</param>
/// <param name="Template">The published template name.</param>
/// <param name="Recipient">The destination mailbox, or empty after retention.</param>
/// <param name="State">The current delivery outcome.</param>
/// <param name="Created">The creation time in Unix seconds.</param>
public sealed record RecentDelivery(Guid Id, string Template, string Recipient, string State, long Created);

/// <summary>
/// Queries website records and maintains suppression and retention policy.
/// </summary>
/// <param name="store">The website messaging store.</param>
public sealed class MessagingAdministration(MessagingStore store)
{
    /// <summary>
    /// Returns one page of website records with credential fields omitted.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="collection">The requested administration collection.</param>
    /// <param name="offset">The number of records to skip.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<IReadOnlyList<Dictionary<string, object?>>> ReadAsync(string website, string collection, int offset, CancellationToken ct)
    {
        var query = collection switch
        {
            "providers" => "SELECT purpose,json_extract(profile,'$.host') AS host,json_extract(profile,'$.port') AS port,json_extract(profile,'$.security') AS security,json_extract(profile,'$.fromAddress') AS sender FROM messaging_providers WHERE site=$p0 ORDER BY purpose",
            "templates" => "SELECT name,locale,max(version) AS version FROM messaging_templates WHERE site=$p0 GROUP BY name,locale ORDER BY name,locale",
            "contacts" => "SELECT email,account,opted_out AS optedOut FROM messaging_contacts WHERE site=$p0 ORDER BY email",
            "consent" => "SELECT email,action,detail,recorded FROM messaging_consent WHERE site=$p0 ORDER BY id DESC",
            "lists" => "SELECT l.name,l.title,l.public,(SELECT count(*) FROM messaging_members m WHERE m.site=l.site AND m.list=l.name) AS members FROM messaging_lists l WHERE site=$p0 ORDER BY name",
            "campaigns" => "SELECT id,title,due,cancelled FROM messaging_campaigns WHERE site=$p0 ORDER BY due DESC,id",
            "deliveries" => "SELECT id,purpose,recipient,template,version,state,created FROM messaging_deliveries WHERE site=$p0 ORDER BY created DESC,id",
            "uncertain" => "SELECT id,purpose,recipient,template,version,state,created FROM messaging_deliveries WHERE site=$p0 AND state='uncertain' ORDER BY created DESC,id",
            "queue" => "SELECT purpose,state,count(*) AS total FROM messaging_deliveries WHERE site=$p0 GROUP BY purpose,state ORDER BY purpose,state",
            "suppression" => "SELECT email,reason FROM messaging_suppression WHERE site=$p0 ORDER BY email",
            _ => throw new KeyNotFoundException()
        };
        using var db = await store.OpenAsync(ct);
        using var command = MessagingStore.Command(db, null, query + " LIMIT 100 OFFSET $p1", store.Site(website).Origin, Math.Max(offset, 0));
        using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row.Add(reader.GetName(i), reader.IsDBNull(i) ? null : reader.GetValue(i));
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>
    /// Reads the sender, pending reviews, and five newest deliveries in one website snapshot.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<(string? Sender, long Uncertain, IReadOnlyList<RecentDelivery> Recent)> OverviewAsync(string website, CancellationToken ct)
    {
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction(deferred: true);
        using var query = MessagingStore.Command(db, tx, """
            SELECT (SELECT json_extract(profile,'$.fromAddress') FROM messaging_providers WHERE site=$p0 AND purpose='Transactional'),
                   (SELECT count(*) FROM messaging_deliveries WHERE site=$p0 AND state='uncertain');
            SELECT id,template,recipient,state,created FROM messaging_deliveries WHERE site=$p0 ORDER BY created DESC,id LIMIT 5;
            """, site);
        using var rows = await query.ExecuteReaderAsync(ct);
        await rows.ReadAsync(ct);
        var sender = rows.IsDBNull(0) ? null : rows.GetString(0);
        var uncertain = rows.GetInt64(1);
        await rows.NextResultAsync(ct);
        var recent = new List<RecentDelivery>(5);
        while (await rows.ReadAsync(ct))
        {
            recent.Add(new(Guid.Parse(rows.GetString(0)), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetInt64(4)));
        }
        return (sender, uncertain, recent);
    }

    /// <summary>
    /// Reads a website delivery receipt without returning its stored message or credentials.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="id">The delivery identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<DeliveryReceipt?> ReceiptAsync(string website, Guid id, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var query = MessagingStore.Command(db, null,
            "SELECT state FROM messaging_deliveries WHERE site=$p0 AND id=$p1", store.Site(website).Origin, id.ToString("N"));
        var state = await query.ExecuteScalarAsync(ct) as string;
        return state == null ? null : new(id, state);
    }

    /// <summary>
    /// Blocks a destination and records the operator and supporting evidence.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="email">The destination mailbox.</param>
    /// <param name="reason">The verified suppression category.</param>
    /// <param name="evidence">The recorded evidence for this change.</param>
    /// <param name="actor">The authenticated operator.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task SuppressAsync(string website, string email, string reason, string evidence, string actor, CancellationToken ct)
    {
        if (!EmailTemplates.Mailbox(email) || reason is not ("bounce" or "complaint" or "blocked") ||
            string.IsNullOrWhiteSpace(evidence) || evidence.Length > 500)
        {
            throw new ArgumentException("Supply a valid suppression reason and evidence.");
        }
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        using var command = MessagingStore.Command(db, tx, """
            INSERT INTO messaging_suppression VALUES($p0,$p1,$p2) ON CONFLICT(site,email)
              DO UPDATE SET reason=CASE WHEN excluded.reason='complaint' THEN reason ELSE excluded.reason END;
            INSERT INTO messaging_consent(site,email,action,detail) VALUES($p0,$p1,$p2,$p3);
            """, store.Site(website).Origin, email, reason, actor + ": " + evidence);
        await command.ExecuteNonQueryAsync(ct);
        tx.Commit();
    }

    /// <summary>
    /// Queues an operator test using the current transactional sender.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="template">The website template key.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="variables">The named template substitutions.</param>
    /// <param name="recipient">The destination mailbox.</param>
    /// <param name="actor">The authenticated operator.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<Guid> TestAsync(string website, string template, string locale, Dictionary<string, string> variables,
        string recipient, string actor, CancellationToken ct)
    {
        return await TestAsync(website, template, locale, variables, recipient, actor, null, ct);
    }

    /// <summary>
    /// Queues a test against the selected published version.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="template">The template name.</param>
    /// <param name="locale">The template language tag.</param>
    /// <param name="variables">The values used for template substitutions.</param>
    /// <param name="recipient">The destination mailbox.</param>
    /// <param name="actor">The authenticated operator.</param>
    /// <param name="version">The selected version, or null for the latest.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<Guid> TestAsync(string website, string template, string locale, Dictionary<string, string> variables,
        string recipient, string actor, long? version, CancellationToken ct)
    {
        if (!EmailTemplates.Mailbox(recipient))
        {
            throw new ArgumentException("Invalid test recipient.");
        }
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var preview = await EmailTemplates.RenderAsync(db, tx, site, template, EmailTemplates.Locale(locale), variables, ct, version);
        var id = await TransactionalEmail.InsertAsync(db, tx, site, "$operator/" + actor, Guid.NewGuid().ToString("N"), "test",
            MessagePurpose.Transactional, recipient, template, preview, ct);
        tx.Commit();
        return id;
    }

    /// <summary>
    /// Redacts expired delivery content and removes expired authorization records.
    /// </summary>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task PruneAsync(CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        using var prune = MessagingStore.Command(db, tx, """
            DELETE FROM messaging_tokens WHERE expires<=unixepoch();
            DELETE FROM messaging_limits WHERE hour<unixepoch()/3600-1;
            UPDATE messaging_deliveries SET plain='',html=NULL,subject='',recipient='',profile='{}'
            WHERE state IN ('accepted','rejected','cancelled','suppressed','failed') AND recipient!=''
              AND created<unixepoch()-86400*$p0 AND id NOT IN (SELECT id FROM messaging_outbox);
            UPDATE messaging_audience SET recipient=delivery,unsubscribe='' WHERE unsubscribe!='' AND delivery IN (SELECT id FROM messaging_deliveries WHERE recipient='');
            DELETE FROM messaging_consent WHERE recorded<unixepoch()-86400*$p1;
            """, store.Retention.DeliveryContentDays, store.Retention.ConsentHistoryDays);
        await prune.ExecuteNonQueryAsync(ct);
        tx.Commit();
    }
}

/// <summary>
/// Defines website data retention intervals. Journal reservations survive queue replay.
/// </summary>
public sealed class MessagingRetention
{
    public int DeliveryContentDays { get; set; } = 90;
    public int ConsentHistoryDays { get; set; } = 730;
}

/// <summary>
/// Removes expired tokens and sensitive terminal delivery content daily.
/// </summary>
/// <param name="admin">The website administration service.</param>
/// <param name="log">The host logger.</param>
internal sealed class MessagingMaintenance(MessagingAdministration admin, ILogger<MessagingMaintenance> log) : BackgroundService
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await admin.PruneAsync(ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Messaging retention could not finish.");
            }
            await Task.Delay(TimeSpan.FromDays(1), ct);
        }
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Wafish.Messaging;

/// <summary>
/// Defines a campaign audience and the template to freeze when scheduling.
/// </summary>
/// <param name="Title">The display title.</param>
/// <param name="Lists">The selected website list identifiers.</param>
/// <param name="Template">The website template key.</param>
/// <param name="Locale">The template language tag.</param>
/// <param name="Variables">The named template substitutions.</param>
/// <param name="Due">The earliest scheduled delivery time.</param>
public sealed record CampaignRequest(string Title, string[] Lists, string Template, string Locale,
    Dictionary<string, string> Variables, DateTimeOffset Due);

/// <summary>
/// Reports a campaign's recipient counts by delivery state.
/// </summary>
/// <param name="Id">The durable operation identifier.</param>
/// <param name="Title">The display title.</param>
/// <param name="Due">The earliest scheduled delivery time.</param>
/// <param name="Cancelled">Whether cancellation was requested.</param>
/// <param name="Counts">Recipient totals by delivery state.</param>
public sealed record CampaignProgress(Guid Id, string Title, DateTimeOffset Due, bool Cancelled, Dictionary<string, long> Counts);

/// <summary>
/// Schedules immutable audiences and controls deliveries that have yet to start.
/// </summary>
/// <param name="store">The website messaging store.</param>
public sealed class Campaigns(MessagingStore store)
{
    /// <summary>
    /// Freezes the audience, template, and sender before publishing campaign work.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="request">The inputs for this operation.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<Guid> ScheduleAsync(string website, CampaignRequest request, CancellationToken ct)
    {
        if (request.Title is not { Length: > 0 and <= 200 } || request.Variables == null)
        {
            throw new ArgumentException("Supply a campaign title and template inputs.");
        }
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var lists = await Subscriptions.ValidateListsAsync(db, tx, site, request.Lists, false, ct);
        if (lists.Length == 0)
        {
            throw new ArgumentException("Select at least one audience list.");
        }
        var preview = await EmailTemplates.RenderAsync(db, tx, site, request.Template, EmailTemplates.Locale(request.Locale), request.Variables, ct);
        var id = Guid.NewGuid();
        var key = id.ToString("N");
        var due = request.Due.ToUnixTimeSeconds();
        var json = JsonSerializer.Serialize(lists);
        using var campaign = MessagingStore.Command(db, tx, """
            INSERT INTO messaging_campaigns(id,site,title,lists,due,template,version) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)
            """, key, site, request.Title, json, due, request.Template, preview.Version);
        await campaign.ExecuteNonQueryAsync(ct);
        // Page by mailbox inside one transaction. Other writes cannot change this audience snapshot.
        var after = "";
        while (true)
        {
            using var select = MessagingStore.Command(db, tx, """
                SELECT c.email FROM messaging_contacts c WHERE c.site=$p0 AND c.email>$p1 AND c.opted_out=0
                AND EXISTS(SELECT 1 FROM messaging_members m WHERE m.site=c.site AND m.email=c.email
                    AND m.list IN (SELECT value FROM json_each($p2)))
                AND NOT EXISTS(SELECT 1 FROM messaging_suppression s WHERE s.site=c.site AND s.email=c.email)
                ORDER BY c.email LIMIT 256
                """, site, after, json);
            var page = new List<string>();
            using (var row = await select.ExecuteReaderAsync(ct))
            {
                while (await row.ReadAsync(ct))
                {
                    page.Add(row.GetString(0));
                }
            }
            if (page.Count == 0)
            {
                break;
            }
            foreach (var email in page)
            {
                var lifetime = Math.Max(0, due - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) + 90L * 86400;
                var token = await Subscriptions.TokenAsync(db, tx, site, email, "unsubscribe", lists, lifetime, ct);
                var url = site + "/_wafish/messaging/unsubscribe?token=" + token;
                var content = new EmailContent(preview.Content.Subject, preview.Content.Text + "\n\nUnsubscribe: " + url,
                    preview.Content.Html == null ? null : preview.Content.Html + "<p><a href=\"" + url + "\">Unsubscribe</a></p>");
                var delivery = await TransactionalEmail.InsertAsync(db, tx, site, "$campaign/" + key, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email))), key,
                    MessagePurpose.Subscription, email, request.Template, new(preview.Version, content), ct);
                using var audience = MessagingStore.Command(db, tx, """
                    INSERT INTO messaging_audience VALUES($p0,$p1,$p2,$p3);
                    UPDATE messaging_outbox SET due=$p4 WHERE id=$p0;
                    """, delivery.ToString("N"), key, email, url, due);
                await audience.ExecuteNonQueryAsync(ct);
            }
            after = page[^1];
        }
        tx.Commit();
        return id;
    }

    /// <summary>
    /// Cancels campaign recipients whose delivery has yet to start.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task CancelAsync(string website, Guid id, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        using var cmd = MessagingStore.Command(db, tx, """
            UPDATE messaging_campaigns SET cancelled=1 WHERE site=$p0 AND id=$p1;
            UPDATE messaging_deliveries SET state='cancelled' WHERE site=$p0 AND state='queued' AND id IN
                (SELECT delivery FROM messaging_audience WHERE campaign=$p1);
            DELETE FROM messaging_outbox WHERE id IN (SELECT d.id FROM messaging_deliveries d JOIN messaging_audience a ON d.id=a.delivery
                WHERE a.campaign=$p1 AND d.site=$p0 AND d.state='cancelled');
            """, store.Site(website).Origin, id.ToString("N"));
        await cmd.ExecuteNonQueryAsync(ct);
        tx.Commit();
    }

    /// <summary>
    /// Counts campaign recipients by their current delivery state.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<CampaignProgress?> ProgressAsync(string website, Guid id, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var cmd = MessagingStore.Command(db, null, """
            SELECT c.title,c.due,c.cancelled,d.state,count(d.id) FROM messaging_campaigns c
            LEFT JOIN messaging_audience a ON a.campaign=c.id LEFT JOIN messaging_deliveries d ON d.id=a.delivery
            WHERE c.site=$p0 AND c.id=$p1 GROUP BY c.id,d.state
            """, store.Site(website).Origin, id.ToString("N"));
        using var row = await cmd.ExecuteReaderAsync(ct);
        CampaignProgress? result = null;
        while (await row.ReadAsync(ct))
        {
            result ??= new(id, row.GetString(0), DateTimeOffset.FromUnixTimeSeconds(row.GetInt64(1)), row.GetBoolean(2), new());
            if (!row.IsDBNull(3))
            {
                result.Counts.Add(row.GetString(3), row.GetInt64(4));
            }
        }
        return result;
    }
}

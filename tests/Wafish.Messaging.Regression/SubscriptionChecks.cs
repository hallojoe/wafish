using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Messaging;

namespace Wafish.Messaging.Regression;

/// <summary>
/// Exercises consent changes between scheduling and submission using the normal App services.
/// </summary>
internal static class SubscriptionChecks
{
    internal static async Task RunAsync(IServiceProvider services, SqliteConnection db, bool volume)
    {
        var subscriptions = services.GetRequiredService<Subscriptions>();
        var campaigns = services.GetRequiredService<Campaigns>();
        var templates = services.GetRequiredService<EmailTemplates>();
        var deliveries = services.GetRequiredService<MessagingDeliveryStore>();
        var admin = services.GetRequiredService<MessagingAdministration>();
        var ct = CancellationToken.None;
        const string email = "news@example.test";
        foreach (var list in new[] { "news", "events" })
        {
            await subscriptions.SaveListAsync("a", new(list, list), ct);
        }
        await subscriptions.RequestAsync("a", new(email, ["news", "events"]), "loopback", ct);
        using var read = db.CreateCommand();
        read.CommandText = "SELECT plain FROM messaging_deliveries WHERE template='subscription.confirm'";
        var body = (string)(await read.ExecuteScalarAsync(ct))!;
        var token = body[(body.IndexOf("?token=", StringComparison.Ordinal) + 7)..];
        try
        {
            await subscriptions.ConfirmAsync("b", token, ct);
            throw new Exception("Cross-site confirmation succeeded.");
        }
        catch (UnauthorizedAccessException) { }
        var preference = await subscriptions.ConfirmAsync("a", token, ct) ?? throw new Exception("Confirmation failed.");
        if (await subscriptions.ConfirmAsync("a", token, ct) != null)
        {
            throw new Exception("A used token authorized another preference session.");
        }
        await subscriptions.LinkAccountAsync("a", preference, new string('a', 32), ct);
        await subscriptions.ImportAsync("a", "second@example.test", ["news"], "Existing permission record #2", ct);
        await templates.SetProviderAsync("a", MessagePurpose.Subscription, new("localhost", 1025, "Loopback", "news@example.test", "News",
            DkimSelector: "news", DkimCredential: "signing"), ct);
        await templates.PublishAsync("a", "newsletter", "en", new("Newsletter", "News"), ct);
        var request = new CampaignRequest("News", ["news", "events"], "newsletter", "en", new(), DateTimeOffset.UtcNow);
        var id = await campaigns.ScheduleAsync("a", request, ct);
        if ((await campaigns.ProgressAsync("a", id, ct))?.Counts["queued"] != 2 || await campaigns.ProgressAsync("b", id, ct) != null)
        {
            throw new Exception("Audience deduplication or campaign isolation failed.");
        }
        var pending = await deliveries.PendingAsync(MessagePurpose.Subscription, ct);
        var first = await deliveries.ReadAsync(pending[0].Id, ct) ?? throw new Exception();
        var second = await deliveries.ReadAsync(pending[1].Id, ct) ?? throw new Exception();
        var news = first.Recipient == email ? first : second;
        var other = first.Recipient == email ? second : first;
        var unsubscribe = new Uri(news.UnsubscribeUrl!).Query[7..];
        await subscriptions.UnsubscribeAsync("a", unsubscribe, ct);
        await subscriptions.UnsubscribeAsync("a", unsubscribe, ct);
        if (await deliveries.BeginSendAsync(news.Id, ct) || (await subscriptions.PreferencesAsync("a", preference, ct)).Lists.Length != 0)
        {
            throw new Exception("Late unsubscribe did not suppress the scheduled delivery.");
        }
        await campaigns.CancelAsync("a", id, ct);
        if (await deliveries.BeginSendAsync(other.Id, ct) || (await campaigns.ProgressAsync("a", id, ct))?.Counts["cancelled"] != 1)
        {
            throw new Exception("Campaign cancellation lost pending work.");
        }
        await subscriptions.UpdatePreferencesAsync("a", preference, new(["news"], true), ct);
        await admin.SuppressAsync("a", "second@example.test", "complaint", "Verified feedback", "operator", ct);
        var empty = await campaigns.ScheduleAsync("a", request, ct);
        if ((await campaigns.ProgressAsync("a", empty, ct))?.Counts.Count != 0)
        {
            throw new Exception("Global opt-out or complaint suppression failed.");
        }
        read.CommandText = "UPDATE messaging_tokens SET expires=0; UPDATE messaging_deliveries SET created=0 WHERE state='cancelled'";

        await read.ExecuteNonQueryAsync(ct);
        await admin.PruneAsync(ct);
        var redacted = await deliveries.ReadAsync(other.Id, ct);
        if (redacted?.Recipient != "" || redacted.UnsubscribeUrl != "" ||
            (await campaigns.ProgressAsync("a", id, ct))?.Counts["cancelled"] != 1)
        {
            throw new Exception("Retention must remove personal content and preserve campaign counts.");
        }
        var profiles = await admin.ReadAsync("a", "providers", 0, ct);
        if (profiles.Any(row => row.Keys.Any(key => key.Contains("credential", StringComparison.OrdinalIgnoreCase)) ||
            row.Values.Contains("signing") || row.Values.Contains("Secrets:TestKey")))
        {
            throw new Exception("Provider history exposed a secret reference.");
        }
        try
        {
            await subscriptions.PreferencesAsync("a", preference, ct);
            throw new Exception("Expired token authorized access.");
        }
        catch (UnauthorizedAccessException) { }
        Console.WriteLine("PASS consent, site tokens, account linking, campaign deduplication, cancellation, suppression, retention.");
        if (volume)
        {
            read.CommandText = """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<50000)
                INSERT INTO messaging_contacts(site,email) SELECT 'https://a.example.test',printf('volume-%05d@example.test',i) FROM n;
                INSERT INTO messaging_members(site,email,list)
                SELECT site,email,'events' FROM messaging_contacts WHERE email LIKE 'volume-%';
                """;
            await read.ExecuteNonQueryAsync(ct);
            var large = await campaigns.ScheduleAsync("a", request, ct);
            if ((await campaigns.ProgressAsync("a", large, ct))?.Counts["queued"] != 50000 ||
                (await deliveries.PendingAsync(MessagePurpose.Transactional, ct)).Count == 0 ||
                (await deliveries.PendingAsync(MessagePurpose.Subscription, ct)).Count != 100)
            {
                throw new Exception("Large campaign failed to preserve bounded bulk and independent transactional dispatch.");
            }
            // The controlled transport acknowledges one transactional request while all bulk recipients remain queued.
            var priority = (await deliveries.PendingAsync(MessagePurpose.Transactional, ct))[0];
            if (!await deliveries.BeginSendAsync(priority.Id, ct))
            {
                throw new Exception("Transactional work could not start during bulk dispatch.");
            }
            await deliveries.RecordAsync(priority.Id, "accepted", ct);
            if ((await deliveries.ReadAsync(priority.Id, ct))?.State != "accepted" ||
                (await campaigns.ProgressAsync("a", large, ct))?.Counts["queued"] != 50000)
            {
                throw new Exception("Transactional acceptance changed the bulk backlog.");
            }
            Console.WriteLine("PASS transactional acceptance during a 50,000-recipient backlog and bounded dispatch.");
        }
    }
}

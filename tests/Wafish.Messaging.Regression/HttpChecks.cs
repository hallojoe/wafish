using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Wafish.Messaging.Regression;

/// <summary>
/// Exercises the public, application, and operator routes on an isolated loopback host.
/// </summary>
internal static class HttpChecks
{
    internal static async Task RunAsync(WebApplication app, string secret)
    {
        await app.StartAsync();
        try
        {
            var server = app.Services.GetRequiredService<IServer>();
            using var client = new HttpClient { BaseAddress = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            client.DefaultRequestHeaders.Host = "a.example.test";
            const string admin = "/apigateway/api/messaging/a/";
            const string api = "/_wafish/messaging/";
            await ExpectAsync(client.GetAsync(admin + "records/providers"), HttpStatusCode.Unauthorized);
            client.DefaultRequestHeaders.Add("X-Api-Key", secret);
            await ExpectAsync(client.GetAsync("/apigateway/api/messaging/websites"), HttpStatusCode.OK);
            var configured = new EmailProvider("localhost", 1025, "Loopback", "notify@example.test", "Operator test");
            await ExpectAsync(client.PutAsJsonAsync(admin + "providers/Transactional", configured), HttpStatusCode.NoContent);
            var templates = app.Services.GetRequiredService<EmailTemplates>();
            if (await templates.GetProviderAsync("a", MessagePurpose.Transactional) != configured ||
                await templates.LatestVersionAsync("a", "missing", "en") != 0)
            {
                throw new Exception("Operator configuration could not be read by the host.");
            }
            await ExpectAsync(client.PostAsJsonAsync(admin + "templates", new { name = "http", locale = "en",
                content = new EmailContent("HTTP", "Message") }), HttpStatusCode.OK);
            var variables = new Dictionary<string, string>();
            await ExpectAsync(client.PostAsJsonAsync(admin + "preview", new { name = "http", locale = "en", variables }), HttpStatusCode.OK);
            await ExpectAsync(client.PostAsJsonAsync(admin + "test", new { name = "http", locale = "en", variables,
                recipient = "test@example.test" }), HttpStatusCode.OK);
            await ExpectAsync(client.GetAsync(admin + "overview"), HttpStatusCode.OK);
            var original = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(admin + "templates/http/en/1");
            if (original.GetProperty("content").GetProperty("subject").GetString() != "HTTP")
            {
                throw new Exception("The published template was not returned.");
            }
            await templates.PublishAsync("a", "http", "en", new EmailContent("New {{name}}", "{{name}}"));
            var localized = await templates.ReadVersionAsync("a", "http", "en", 2, default);
            if (!localized.Variables.SequenceEqual(["name"]))
            {
                throw new Exception("Repeated variables must produce one input.");
            }
            var pinned = new { name = "http", locale = "en", version = 1, variables, recipient = "test@example.test" };
            using var preview = await client.PostAsJsonAsync(admin + "preview", pinned);
            var rendered = await preview.Content.ReadFromJsonAsync<EmailPreview>();
            if (rendered?.Version != 1 || rendered.Content.Subject != "HTTP")
            {
                throw new Exception("Preview used a different published version.");
            }
            using var sent = await client.PostAsJsonAsync(admin + "test", pinned);
            sent.EnsureSuccessStatusCode();
            var delivery = await sent.Content.ReadFromJsonAsync<Guid>();
            await ExpectAsync(client.GetAsync(admin + "deliveries/" + delivery), HttpStatusCode.OK);
            await ExpectAsync(client.GetAsync(admin.Replace("/a/", "/b/") + "deliveries/" + delivery), HttpStatusCode.NotFound);
            await app.Services.GetRequiredService<MessagingDeliveryStore>().RecordAsync(delivery, "uncertain", default);
            var overview = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(admin + "overview");
            if (overview.GetProperty("sender").GetString() != configured.FromAddress || overview.GetProperty("uncertain").GetInt64() != 1 ||
                overview.GetProperty("recent").GetArrayLength() > 5 || overview.GetProperty("mailpit").ValueKind != System.Text.Json.JsonValueKind.Null)
            {
                throw new Exception("The website overview returned an incorrect sender, review count, inbox, or recent history.");
            }
            await ExpectAsync(client.GetAsync(admin + "templates/http/en/99"), HttpStatusCode.NotFound);
            await ExpectAsync(client.PostAsJsonAsync(admin + "lists", new SubscriptionList("http", "HTTP audience")), HttpStatusCode.NoContent);
            await ExpectAsync(client.PostAsJsonAsync(admin + "contacts", new { email = "import@example.test", lists = new[] { "http" },
                evidence = "Confirmed import record" }), HttpStatusCode.NoContent);
            await ExpectAsync(client.PostAsJsonAsync(admin + "suppression", new { email = "invalid@example.test", reason = "bounce",
                evidence = "Verified report" }), HttpStatusCode.NoContent);
            var campaign = await client.PostAsJsonAsync(admin + "campaigns", new CampaignRequest("HTTP", ["http"], "http", "en", new() { ["name"] = "visitor" }, DateTimeOffset.UtcNow));
            campaign.EnsureSuccessStatusCode();
            var id = await campaign.Content.ReadFromJsonAsync<Guid>();
            await ExpectAsync(client.GetAsync(admin + "campaigns/" + id), HttpStatusCode.OK);
            await ExpectAsync(client.PostAsync(admin + "campaigns/" + id + "/cancel", null), HttpStatusCode.NoContent);
            foreach (var collection in new[] { "providers", "templates", "contacts", "consent", "lists", "campaigns", "deliveries", "queue", "suppression" })
            {
                await ExpectAsync(client.GetAsync(admin + "records/" + collection), HttpStatusCode.OK);
            }
            await ExpectAsync(client.GetAsync(admin + "records/unknown"), HttpStatusCode.NotFound);
            await ExpectAsync(client.GetAsync(api + "lists"), HttpStatusCode.OK);
            await ExpectAsync(client.PostAsJsonAsync(api + "subscribe", new SubscriptionRequest("member@example.test", ["http"])), HttpStatusCode.Accepted);
            using (var db = await app.Services.GetRequiredService<Wafish.Storage.Sqlite.SqliteConnectionFactory>().CreateConnectionAsync())
            {
                await db.OpenAsync();
                using var read = db.CreateCommand();
                read.CommandText = "SELECT plain FROM messaging_deliveries WHERE recipient='member@example.test' AND template='subscription.confirm'";
                var body = (string)(await read.ExecuteScalarAsync())!;
                var link = new Uri(body[(body.IndexOf("https://", StringComparison.Ordinal))..]);
                await ExpectAsync(client.GetAsync(link.PathAndQuery), HttpStatusCode.OK);
                using var confirm = await client.PostAsJsonAsync(link.AbsolutePath, new { token = link.Query[7..] });
                var result = await confirm.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                var token = result.GetProperty("preferenceToken").GetString();
                await ExpectAsync(client.GetAsync(api + "preferences?token=" + token), HttpStatusCode.OK);
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
                await ExpectAsync(client.GetAsync(api + "preferences?token=" + token), HttpStatusCode.OK);
                client.DefaultRequestHeaders.Accept.Clear();
                await ExpectAsync(client.PostAsJsonAsync(api + "preferences", new { token, lists = Array.Empty<string>(), marketingOptOut = true }),
                    HttpStatusCode.NoContent);
            }
            await ExpectAsync(client.GetAsync(api + "preferences?token=invalid"), HttpStatusCode.Forbidden);
            await ExpectAsync(client.PostAsJsonAsync(api + "preferences/link", new { token = "invalid" }), HttpStatusCode.Forbidden);
            var request = new EmailRequest("booking", "customer@example.test", "en", variables, "http");
            await ExpectAsync(client.PostAsJsonAsync(api + "transactional/", request), HttpStatusCode.Unauthorized);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            client.DefaultRequestHeaders.Add("X-Wafish-Client", "booking");
            using var accepted = await client.PostAsJsonAsync(api + "transactional/", request);
            if (accepted.StatusCode != HttpStatusCode.Accepted || accepted.Headers.Location == null)
            {
                throw new Exception("Trusted submission did not return a status URL.");
            }
            await ExpectAsync(client.GetAsync(accepted.Headers.Location), HttpStatusCode.OK);
            await ExpectAsync(client.PostAsJsonAsync(api + "transactional/", request with { Recipient = "different@example.test" }), HttpStatusCode.Conflict);
            await ExpectAsync(client.PostAsJsonAsync(api + "transactional/contacts", new { email = request.Recipient, lists = new[] { "http" },
                permission = "Recorded permission" }), HttpStatusCode.Forbidden);
            client.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
            await ExpectAsync(client.PostAsJsonAsync(api + "transactional/", request), HttpStatusCode.Unauthorized);
            await ExpectAsync(client.GetAsync(api + "lists"), HttpStatusCode.Forbidden);
            client.DefaultRequestHeaders.Authorization = null;
            using var forbidden = await client.GetAsync(admin + "records/contacts");
            if (forbidden.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized))
            {
                throw new Exception("Cross-origin administration was allowed.");
            }
            Console.WriteLine("PASS operator setup, public subscriptions, trusted HTTP, origin and import permissions.");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static async Task ExpectAsync(Task<HttpResponseMessage> response, HttpStatusCode expected)
    {
        using var result = await response;
        if (result.StatusCode != expected)
        {
            throw new Exception($"Expected {expected} for {result.RequestMessage?.RequestUri?.AbsolutePath}. Received {result.StatusCode}.");
        }
    }
}

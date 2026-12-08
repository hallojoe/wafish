using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wafish.Messaging.Besitos;
using Wafish.Storage.Sqlite;

namespace Wafish.Messaging.Integration;

/// <summary>
/// Exercises the composed App with real workers, Mailpit, and a controlled lost acknowledgement.
/// </summary>
internal static class AppWorkflow
{
    internal static async Task RunAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        var connection = builder.Configuration.GetConnectionString("messaging") ?? throw new InvalidOperationException();
        var smtp = new Uri(builder.Configuration["MessagingTest:Smtp"]!);
        var directory = Directory.CreateTempSubdirectory("messaging-workflow-");
        using var key = RSA.Create(2048);
        var recipient = Guid.NewGuid().ToString("N") + "@example.test";
        var config = new Dictionary<string, string?>
        {
            ["Gateway:Storage:Sqlite:ConnectionString"] = "Pooling=false;Data Source=" + Path.Combine(directory.FullName, "test.db"),
            ["Secrets:Signing"] = key.ExportRSAPrivateKeyPem()
        };
        foreach (var site in new[] { "alpha", "beta" })
        {
            var prefix = "Gateway:Messaging:Websites:" + site + ":";
            config[prefix + "Origin"] = "https://" + site + ".example.test";
            config[prefix + "Clients:booking:SecretReference"] = "Secrets:Booking";
            config[prefix + "Clients:booking:Templates:0"] = "welcome";
            config[prefix + "CredentialReferences:signing"] = "Secrets:Signing";
        }

        builder.Configuration.AddInMemoryCollection(config);
        builder.Services.AddWafishStorage().AddWafishMessaging().AddWafishMessagingBesitos(connection);
        using var host = builder.Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        await host.StartAsync(ct);
        try
        {
            var templates = host.Services.GetRequiredService<EmailTemplates>();
            var messages = host.Services.GetRequiredService<TransactionalEmail>();
            var deliveries = host.Services.GetRequiredService<MessagingDeliveryStore>();
            var request = new EmailRequest("welcome", recipient, "en", new() { ["name"] = "A&B" }, "event-1");
            using var client = new HttpClient { BaseAddress = new Uri(builder.Configuration["MessagingTest:Inbox"]!) };
            foreach (var site in new[] { "alpha", "beta" })
            {
                await templates.SetProviderAsync(site, MessagePurpose.Transactional, new(smtp.Host, smtp.Port, "Loopback", site + "@example.test", site), ct);
                await templates.PublishAsync(site, "welcome", "en", new(site, "Hello {{name}}", "<p>{{name}}</p>"), ct);
                var preview = await templates.PreviewAsync(site, "welcome", "en", request.Variables, ct);
                var receipt = await messages.SubmitAsync(site, "booking", request, ct);
                await WaitAsync(deliveries, receipt.Id, "accepted", ct);
                var message = await CapturedAsync(client, recipient, site, ct);
                if (message.GetProperty("HTML").GetString()?.TrimEnd() != preview.Content.Html ||
                    message.GetProperty("Text").GetString()?.TrimEnd() != preview.Content.Text ||
                    message.GetProperty("From").GetProperty("Address").GetString() != site + "@example.test")
                {
                    throw new Exception("Website profile or template preview differs from Mailpit.");
                }
            }

            // Simulate process loss after journal acceptance and after queue publication.
            using (var db = await host.Services.GetRequiredService<SqliteConnectionFactory>().CreateConnectionAsync(ct))
            {
                await db.OpenAsync(ct);
                // Leave the ticket pending after its first successful enqueue, then restart publication.
                using var fault = db.CreateCommand();
                fault.CommandText = "CREATE TRIGGER pause_publish BEFORE DELETE ON messaging_outbox BEGIN SELECT RAISE(ABORT,'test interruption'); END";
                await fault.ExecuteNonQueryAsync(ct);
                var retriedRequest = request with { IdempotencyKey = "publish-interruption", Recipient = "publish-" + recipient };
                var retried = await messages.SubmitAsync("alpha", "booking", retriedRequest, ct);
                await WaitAsync(deliveries, retried.Id, "accepted", ct);
                if (!(await deliveries.PendingAsync(MessagePurpose.Transactional, ct)).Any(ticket => ticket.Id == retried.Id))
                {
                    throw new Exception("Test did not interrupt publication.");
                }
                fault.CommandText = "DROP TRIGGER pause_publish";
                await fault.ExecuteNonQueryAsync(ct);
                while ((await deliveries.PendingAsync(MessagePurpose.Transactional, ct)).Any(ticket => ticket.Id == retried.Id))
                {
                    await Task.Delay(100, ct);
                }
                await CapturedAsync(client, retriedRequest.Recipient, "alpha", ct);
                var accepted = await messages.SubmitAsync("alpha", "booking", request, ct);
                using var replay = db.CreateCommand();
                replay.CommandText = """
                    UPDATE messaging_deliveries SET state='sending' WHERE id=$id;
                    INSERT INTO messaging_outbox(id) VALUES($id);
                    """;
                replay.Parameters.AddWithValue("$id", accepted.Id.ToString("N"));
                await replay.ExecuteNonQueryAsync(ct);
                await WaitAsync(deliveries, accepted.Id, "accepted", ct);
                await CapturedAsync(client, recipient, "alpha", ct);
                replay.CommandText = "UPDATE messaging_deliveries SET created=0 WHERE id=$id";
                await replay.ExecuteNonQueryAsync(ct);
                await host.Services.GetRequiredService<MessagingAdministration>().PruneAsync(ct);
                var retained = await messages.SubmitAsync("alpha", "booking", request, ct);
                if (retained.Id != accepted.Id || retained.State != "accepted" ||
                    (await deliveries.ReadAsync(retained.Id, ct))?.Recipient != "")
                {
                    throw new Exception("Retention must preserve the original receipt and redact its content.");
                }
            }

            var subscriptions = host.Services.GetRequiredService<Subscriptions>();
            await subscriptions.SaveListAsync("alpha", new("news", "News"), ct);
            await subscriptions.ImportAsync("alpha", recipient, ["news"], "Test consent", ct);
            await templates.PublishAsync("alpha", "newsletter", "en", new("Signed newsletter", "News"), ct);
            await templates.SetProviderAsync("alpha", MessagePurpose.Subscription, new(smtp.Host, smtp.Port, "Loopback", "alpha@example.test", "Alpha",
                DkimSelector: "news", DkimCredential: "signing"), ct);
            var campaigns = host.Services.GetRequiredService<Campaigns>();
            var bulk = host.Services.GetRequiredService<global::Besitos.Worker.QueueRuntime>().Workers["bulk"];
            bulk.Pause();
            var campaign = await campaigns.ScheduleAsync("alpha", new("News", ["news"], "newsletter", "en", new(), DateTimeOffset.UtcNow), ct);
            var independent = await messages.SubmitAsync("alpha", "booking", request with
            {
                Recipient = "priority-" + recipient,
                IdempotencyKey = "priority"
            }, ct);
            await WaitAsync(deliveries, independent.Id, "accepted", ct);
            if ((await campaigns.ProgressAsync("alpha", campaign, ct))?.Counts.GetValueOrDefault("queued") != 1)
            {
                throw new Exception("The paused bulk group must retain its independent backlog.");
            }
            bulk.StartProcessing();
            while ((await campaigns.ProgressAsync("alpha", campaign, ct))?.Counts.GetValueOrDefault("accepted") != 1)
            {
                await Task.Delay(100, ct);
            }
            var newsletter = await CapturedAsync(client, recipient, "Signed newsletter", ct);
            var raw = await client.GetByteArrayAsync("api/v1/message/" + newsletter.GetProperty("ID").GetString() + "/raw", ct);
            using var stream = new MemoryStream(raw);
            using var mime = await MimeKit.MimeMessage.LoadAsync(stream, ct);
            var signature = mime.Headers["DKIM-Signature"] ?? throw new Exception("Missing signature.");
            var verifier = new MimeKit.Cryptography.DkimVerifier(new TestKey(key));
            var signed = mime.Headers.Single(header => header.Id == MimeKit.HeaderId.DkimSignature);
            if (!verifier.Verify(mime, signed, ct) || !signature.Contains("list-unsubscribe", StringComparison.OrdinalIgnoreCase) ||
                !signature.Contains("list-unsubscribe-post", StringComparison.OrdinalIgnoreCase) ||
                mime.Headers["List-Unsubscribe-Post"] != "List-Unsubscribe=One-Click")
            {
                throw new Exception("The unsubscribe headers lack DKIM coverage.");
            }
            var unsubscribeUrl = new Uri((mime.Headers["List-Unsubscribe"] ?? throw new Exception("Missing unsubscribe header.")).Trim('<', '>'));
            await subscriptions.UnsubscribeAsync("alpha", unsubscribeUrl.Query[7..], ct);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var fixture = ReceiveSubmissionAsync(listener, null, ct);
                await templates.SetProviderAsync("alpha", MessagePurpose.Transactional, new("127.0.0.1",
                    ((IPEndPoint)listener.LocalEndpoint).Port, "Loopback", "alpha@example.test", "Alpha"), ct);
                var uncertain = await messages.SubmitAsync("alpha", "booking", request with { IdempotencyKey = "uncertain" }, ct);
                await fixture;
                await WaitAsync(deliveries, uncertain.Id, "uncertain", ct);
                var review = host.Services.GetRequiredService<IMessagingReconciliation>();
                var attempt = await review.AttemptAsync("alpha", uncertain.Id, ct) ?? throw new Exception("Missing journal attempt.");
                await review.ResolveAsync("alpha", uncertain.Id, attempt, true, "Controlled recipient captured DATA before disconnect.", "test", ct);
                await WaitAsync(deliveries, uncertain.Id, "accepted", ct);
                if (listener.Pending())
                {
                    throw new Exception("SMTP was retried after uncertain acceptance.");
                }
                var rejection = ReceiveSubmissionAsync(listener, 550, ct);
                var rejected = await messages.SubmitAsync("alpha", "booking", request with { IdempotencyKey = "rejected" }, ct);
                await rejection;
                await WaitAsync(deliveries, rejected.Id, "rejected", ct);

                var temporary = await messages.SubmitAsync("alpha", "booking", request with { IdempotencyKey = "temporary" }, ct);
                for (var attemptNumber = 0; attemptNumber < 5; attemptNumber++)
                {
                    await ReceiveSubmissionAsync(listener, 450, ct);
                }
                await WaitAsync(deliveries, temporary.Id, "failed", ct);

                var lost = ReceiveSubmissionAsync(listener, null, ct);
                var retry = await messages.SubmitAsync("alpha", "booking", request with { IdempotencyKey = "operator-retry" }, ct);
                await lost;
                await WaitAsync(deliveries, retry.Id, "uncertain", ct);
                var retryAttempt = await review.AttemptAsync("alpha", retry.Id, ct) ?? throw new Exception();
                var successfulRetry = ReceiveSubmissionAsync(listener, 250, ct);
                await review.ResolveAsync("alpha", retry.Id, retryAttempt, false, "Fixture discarded the first submission.", "test", ct);
                await successfulRetry;
                await WaitAsync(deliveries, retry.Id, "accepted", ct);
            }
            finally
            {
                listener.Stop();
            }
            Console.WriteLine("PASS two senders, preview parity, signed campaign, one-click token, lost SMTP response, audited reconciliation.");
        }
        finally
        {
            await host.StopAsync();
            directory.Delete(true);
        }
    }

    private sealed class TestKey(RSA key) : MimeKit.Cryptography.IDkimPublicKeyLocator
    {
        public Org.BouncyCastle.Crypto.AsymmetricKeyParameter LocatePublicKey(string methods, string domain, string selector, CancellationToken ct)
        {
            if (domain != "example.test" || selector != "news")
            {
                throw new InvalidOperationException("Unexpected signing identity.");
            }
            return Org.BouncyCastle.Security.PublicKeyFactory.CreateKey(key.ExportSubjectPublicKeyInfo());
        }

        public Task<Org.BouncyCastle.Crypto.AsymmetricKeyParameter> LocatePublicKeyAsync(string methods, string domain, string selector, CancellationToken ct)
            => Task.FromResult(LocatePublicKey(methods, domain, selector, ct));
    }

    private static async Task WaitAsync(MessagingDeliveryStore deliveries, Guid id, string state, CancellationToken ct)
    {
        while ((await deliveries.ReadAsync(id, ct))?.State != state)
        {
            await Task.Delay(100, ct);
        }
    }

    private static async Task<JsonElement> CapturedAsync(HttpClient client, string recipient, string subject, CancellationToken ct)
    {
        var search = await client.GetFromJsonAsync<JsonElement>("api/v1/search?query=" + Uri.EscapeDataString("to:" + recipient), ct);
        var message = search.GetProperty("messages").EnumerateArray().Single(row => row.GetProperty("Subject").GetString() == subject &&
            row.GetProperty("To").EnumerateArray().Any(address => address.GetProperty("Address").GetString() == recipient));
        return await client.GetFromJsonAsync<JsonElement>("api/v1/message/" + message.GetProperty("ID").GetString(), ct);
    }

    private static async Task ReceiveSubmissionAsync(TcpListener listener, int? reply, CancellationToken ct)
    {
        using var socket = await listener.AcceptTcpClientAsync(ct);
        using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        using var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
        await writer.WriteLineAsync("220 fixture.example.test SMTP");
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line == "DATA")
            {
                await writer.WriteLineAsync("354 End with a dot");
                while (await reader.ReadLineAsync(ct) is { } data)
                {
                    if (data == ".")
                    {
                        if (reply != null)
                        {
                            await writer.WriteLineAsync(reply + " fixture response");
                        }
                        return;
                    }
                }
                throw new EndOfStreamException();
            }
            await writer.WriteLineAsync("250 OK");
        }
        throw new EndOfStreamException();
    }
}

using Wafish.Messaging.Regression;
using Wafish.Messaging.Administration;
using Wafish.Administration;
using Wafish.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Messaging;
using Wafish.Storage.Sqlite;

var directory = Directory.CreateTempSubdirectory("wafish-messaging-");
try
{
    var builder = WebApplication.CreateBuilder();
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Gateway:Storage:Sqlite:ConnectionString"] = "Pooling=false;Data Source=" + Path.Combine(directory.FullName, "gateway.db"),
        ["Gateway:Messaging:Websites:a:Origin"] = "https://a.example.test",
        ["Gateway:Messaging:Websites:a:CredentialReferences:signing"] = "Secrets:TestKey",
        ["Gateway:Messaging:Websites:a:Clients:booking:SecretReference"] = "Secrets:BookingA",
        ["Gateway:Messaging:Websites:a:Clients:booking:Templates:0"] = "booking",
        ["Gateway:Messaging:Websites:b:Origin"] = "https://b.example.test",
        ["Gateway:Messaging:Websites:b:Clients:booking:SecretReference"] = "Secrets:BookingB",
        ["Gateway:Messaging:Websites:b:Clients:booking:Templates:0"] = "booking"
    });
    builder.Services.AddWafishStorage();
    using (var original = builder.Services.BuildServiceProvider())
    {
        if (original.GetService<MessagingStore>() != null)
        {
            throw new Exception("Storage enabled Messaging implicitly.");
        }
        using var baseline = await original.GetRequiredService<SqliteConnectionFactory>().CreateConnectionAsync();
        await baseline.OpenAsync();
        using var tables = baseline.CreateCommand();
        tables.CommandText = "SELECT count(*) FROM sqlite_master WHERE name LIKE 'messaging_%'";
        Assert((long)(await tables.ExecuteScalarAsync())! == 0, "Runtime-only database has no App tables.");
    }

    var secret = Guid.NewGuid().ToString("N");
    builder.Configuration["Gateway:Dashboard:Auth:AuthMode"] = "ApiKey";
    builder.Configuration["Gateway:Dashboard:Auth:ApiKey"] = secret;
    builder.Configuration["Gateway:Dashboard:Auth:JwtSecret"] = Guid.NewGuid().ToString("N");
    builder.Configuration["Gateway:Dashboard:Auth:TwoFactorStatePath"] = Path.Combine(directory.FullName, "twofactor.json");
    builder.Configuration["Secrets:BookingA"] = secret;
    builder.Services.AddWafishRuntime().AddWafishAdministration();
    builder.Services.AddWafishMessaging();
    await using var app = builder.Build();
    app.Urls.Add("http://127.0.0.1:0");
    // The test transport terminates locally. Supply the HTTPS website identity normally set by the gateway.
    app.Use((context, next) => { context.Request.Scheme = "https"; return next(context); });
    app.MapWafishMessagingAdministration();
    app.MapWafishMessaging();
    var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).ToArray();
    Assert(routes.Length >= 2, "Messaging maps the trusted entry points.");
    var templates = app.Services.GetRequiredService<EmailTemplates>();
    var messages = app.Services.GetRequiredService<TransactionalEmail>();
    var deliveries = app.Services.GetRequiredService<MessagingDeliveryStore>();
    var request = new EmailRequest("booking", "customer@example.test", "en", new() { ["firstName"] = "A&B" }, "booking-42");
    foreach (var site in new[] { "a", "b" })
    {
        await templates.SetProviderAsync(site, MessagePurpose.Transactional, new("localhost", 1025, "Loopback", site + "@example.test", site));
        await templates.PublishAsync(site, "booking", "en", new("Booking {{firstName}}", site + ": {{firstName}}", "<p>{{firstName}}</p>"));
    }

    var preview = await templates.PreviewAsync("a", "booking", "en", request.Variables);
    Assert(preview.Content.Html == "<p>A&amp;B</p>", "HTML variables are escaped.");
    var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => messages.SubmitAsync("a", "booking", request))));
    var id = results.Select(r => r.Id).Distinct().Single();
    Assert(await messages.StatusAsync("b", "booking", id) == null, "Another website cannot read the receipt.");
    var other = await messages.SubmitAsync("b", "booking", request);
    Assert(other.Id != id, "Caller keys are isolated by website.");
    var delivery = await deliveries.ReadAsync(id, default);
    Assert(delivery?.Content == preview.Content && delivery.Provider.FromAddress == "a@example.test", "Preview and sender match persisted delivery.");
    Assert((await deliveries.ReadAsync(other.Id, default))?.Provider.FromAddress == "b@example.test", "Sender selection is website scoped.");
    await templates.PublishAsync("a", "booking", "en", new("Updated", "Updated"));
    Assert((await messages.SubmitAsync("a", "booking", request)).Id == id && (await deliveries.ReadAsync(id, default))?.Content == preview.Content,
        "Publishing a template preserves an existing delivery.");
    try
    {
        await messages.SubmitAsync("a", "booking", request with { Recipient = "different@example.test" });
        throw new Exception("Conflicting request accepted.");
    }
    catch (MessagingConflictException) { }
    try
    {
        await messages.SubmitAsync("a", "unknown", request);
        throw new Exception("Unknown client accepted.");
    }
    catch (UnauthorizedAccessException) { }

    using var db = await app.Services.GetRequiredService<SqliteConnectionFactory>().CreateConnectionAsync();
    await db.OpenAsync();
    using var fault = db.CreateCommand();
    fault.CommandText = "CREATE TRIGGER test_fail BEFORE INSERT ON messaging_outbox BEGIN SELECT RAISE(ABORT,'test rollback'); END";
    await fault.ExecuteNonQueryAsync();
    try
    {
        await messages.SubmitAsync("a", "booking", request with { IdempotencyKey = "failed" });
        throw new Exception("Injected failure did not abort.");
    }
    catch (SqliteException) { }
    fault.CommandText = "SELECT count(*) FROM messaging_deliveries WHERE request_key='failed'";
    Assert((long)(await fault.ExecuteScalarAsync())! == 0, "Outbox failure rolls back the delivery.");
    Assert((await deliveries.PendingAsync(MessagePurpose.Transactional, default)).Count == 2, "One outbox entry per committed delivery.");
    fault.CommandText = "DROP TRIGGER test_fail";
    await fault.ExecuteNonQueryAsync();
    await SubscriptionChecks.RunAsync(app.Services, db, args.Contains("--volume", StringComparer.Ordinal));
    await HttpChecks.RunAsync(app, secret);
    Console.WriteLine("PASS messaging storage upgrade, website isolation, template versioning, sender snapshots, concurrent retries, rollback.");
}
finally
{
    directory.Delete(true);
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

using System.Net.Http.Json;
using System.Text.Json;
using Besitos;
using Besitos.Email;
using Besitos.Postgres;
using Besitos.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

if (args is ["workflow"])
{
    await Wafish.Messaging.Integration.AppWorkflow.RunAsync();
    return;
}

if (args is not [var operation] || !Guid.TryParse(operation, out var operationId) || operationId == Guid.Empty)
{
    throw new ArgumentException("Supply the same operation GUID to the first process and the replay process.");
}

var builder = Host.CreateApplicationBuilder();
var connection = builder.Configuration.GetConnectionString("messaging")
    ?? throw new InvalidOperationException("Set ConnectionStrings__messaging to the isolated Aspire test database.");
var smtp = new Uri(builder.Configuration["MessagingTest:Smtp"] ?? throw new InvalidOperationException("Set MessagingTest__Smtp."));
var inbox = new Uri(builder.Configuration["MessagingTest:Inbox"] ?? throw new InvalidOperationException("Set MessagingTest__Inbox."));
var scope = new ProtectedEmailOptions("wafish/integration");
var queue = "messaging.verify." + operationId.ToString("N");
var journal = new RelationalEmailDeliveryJournal(() => new NpgsqlConnection(connection), EmailJournalProvider.Postgres);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var token = timeout.Token;
await journal.InitializeAsync(token);
builder.Services.AddPostgresQueue(connection);
builder.Services.AddSingleton<IEmailDeliveryJournal>(journal);
builder.Services.AddProtectedEmailBatches(new SmtpOptions
{
    Host = smtp.Host,
    Port = smtp.Port,
    FromAddress = "wafish@example.test",
    FromName = "Wafish"
}, scope);
builder.Services.AddQueueWorker(new QueueWorkerOptions { QueueName = queue, Concurrency = 1 });

using var host = builder.Build();
var services = host.Services;
await services.GetRequiredService<IQueueSchema>().InitializeAsync(token);
var subject = "Wafish integration " + operationId.ToString("N");
var recipient = operationId.ToString("N") + "@example.test";
var batch = new ProtectedEmailBatch(operationId, subject, "Replay verification", [new EmailRecipient("visitor", recipient)]);
var item = await services.GetRequiredService<IQueueStore>().EnqueueAsync(batch.ToEnvelope(queue), token);
await host.StartAsync(token);
try
{
    var administration = services.GetRequiredService<IQueueAdministration>();
    while (await administration.GetAsync(item, token) is { } pending)
    {
        if (pending.State == QueueState.Dead)
        {
            throw new InvalidOperationException("The verification message entered the dead-letter queue.");
        }

        await Task.Delay(100, token);
    }

    var key = ProtectedMailKitBatchSender.BatchKey(scope, operationId);
    var records = await journal.ReadAsync(key, token);
    if (records is not [{ State: EmailDeliveryState.Accepted }])
    {
        throw new InvalidOperationException("Expected one accepted journal recipient.");
    }

    using var client = new HttpClient { BaseAddress = inbox };
    var search = await client.GetFromJsonAsync<JsonElement>("api/v1/search?query=" + Uri.EscapeDataString("to:" + recipient), token);
    var summary = search.GetProperty("messages").EnumerateArray().Single();
    var message = await client.GetFromJsonAsync<JsonElement>("api/v1/message/" + summary.GetProperty("ID").GetString(), token);
    if (search.GetProperty("messages_count").GetInt32() != 1 || message.GetProperty("Subject").GetString() != subject ||
        message.GetProperty("Text").GetString()?.TrimEnd() != batch.Text || message.GetProperty("From").GetProperty("Address").GetString() != "wafish@example.test" ||
        message.GetProperty("To").EnumerateArray().Single().GetProperty("Address").GetString() != recipient)
    {
        throw new InvalidOperationException("The captured email differs from the submitted email.");
    }

    Console.WriteLine($"PASS {AppContext.TargetFrameworkName} operation={operationId} queueItem={item} accepted=1 captured=1");
}
finally
{
    await host.StopAsync();
}

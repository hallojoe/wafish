using System.Text.Json;
using Besitos;
using Besitos.Email;
using Besitos.Postgres;
using Besitos.Worker;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Wafish.Messaging.Besitos;

/// <summary>
/// Composes the optional PostgreSQL execution and SMTP adapter.
/// </summary>
public static class MessagingQueue
{
    internal const string Command = "wafish.messaging.email.v1";

    /// <summary>
    /// Adds the protected recipient journal and independent transactional and bulk workers.
    /// </summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="connectionString">The shared PostgreSQL queue and journal database.</param>
    public static IServiceCollection AddWafishMessagingBesitos(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddSingleton(new DeliveryLock(connectionString));
        services.AddSingleton<IMessagingReconciliation, EmailReconciliation>();
        services.AddSingleton(new RelationalEmailDeliveryJournal(() => new NpgsqlConnection(connectionString), EmailJournalProvider.Postgres));
        services.AddQueueHandler<EmailHandler>(Command);
        services.AddHostedService<MessagingQueueInitialization>();
        services.AddQueueRuntime(runtime => runtime
            .AddProvider(PostgresQueueStore.Descriptor, (_, _) => QueueStoreInstance.FromStore(new PostgresQueueStore(connectionString)))
            .AddStore("messaging", PostgresQueueStore.Descriptor.Id, new Dictionary<string, string>())
            .AddGroup("transactional", "messaging", new QueueWorkerOptions { QueueName = "messaging.transactional", Concurrency = 2 }, [Command])
            .AddGroup("bulk", "messaging", new QueueWorkerOptions { QueueName = "messaging.bulk", Concurrency = 1 }, [Command]));
        services.AddHostedService<OutboxDispatcher>();
        return services;
    }
}

/// <summary>
/// Initializes the journal and queue before consumers acquire work.
/// </summary>
/// <param name="journal">The protected recipient journal.</param>
internal sealed class MessagingQueueInitialization(RelationalEmailDeliveryJournal journal) : IHostedService
{
    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken ct)
    {
        await journal.InitializeAsync(ct);
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Transfers committed delivery identifiers to their Besitos queues.
/// </summary>
/// <param name="deliveries">The Wafish delivery ledger.</param>
/// <param name="runtime">The configured Besitos worker runtime.</param>
/// <param name="log">The host logger.</param>
internal sealed class OutboxDispatcher(MessagingDeliveryStore deliveries, QueueRuntime runtime, ILogger<OutboxDispatcher> log) : BackgroundService
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var queue = runtime.GetStore("messaging").Store ?? throw new InvalidOperationException("The messaging queue is unavailable.");
        while (!stoppingToken.IsCancellationRequested)
        {
            var count = 0;
            try
            {
                foreach (var purpose in new[] { MessagePurpose.Transactional, MessagePurpose.Subscription })
                {
                    var ids = await deliveries.PendingAsync(purpose, stoppingToken);
                    if (ids.Count == 0)
                    {
                        continue;
                    }

                    var name = purpose == MessagePurpose.Transactional ? "messaging.transactional" : "messaging.bulk";
                    var envelopes = ids.Select(message => new Envelope(MessagingQueue.Command, JsonSerializer.Serialize(new DeliveryJob(message.Id)),
                        "application/json", QueueName: name, Id: message.Ticket)).ToArray();
                    await queue.EnqueueBatchAsync(envelopes, stoppingToken);
                    foreach (var id in ids)
                    {
                        await deliveries.PublishedAsync(id, stoppingToken);
                    }
                    count += ids.Count;
                }
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Messaging outbox dispatch failed. Pending operations will retry.");
                count = 0;
            }
            if (count == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
    }
}

/// <summary>
/// Identifies a delivery without exposing its contents in the queue.
/// </summary>
/// <param name="Id">The durable operation identifier.</param>
internal sealed record DeliveryJob(Guid Id);

/// <summary>
/// Resolves immutable content and uses the protected recipient journal before SMTP submission.
/// </summary>
/// <param name="deliveries">The Wafish delivery ledger.</param>
/// <param name="store">The website messaging store.</param>
/// <param name="journal">The protected recipient journal.</param>
/// <param name="config">The host configuration containing approved secret references.</param>
/// <param name="locks">The shared delivery lock provider.</param>
internal sealed class EmailHandler(MessagingDeliveryStore deliveries, MessagingStore store, RelationalEmailDeliveryJournal journal,
    IConfiguration config, DeliveryLock locks) : JsonCommandHandler<DeliveryJob>
{
    /// <inheritdoc/>
    protected override async Task HandleAsync(QueueItem item, DeliveryJob job, CancellationToken ct)
    {
        await using var sendLock = await locks.AcquireAsync(job.Id, ct);
        var delivery = await deliveries.ReadAsync(job.Id, ct);
        if (delivery == null || delivery.State is "accepted" or "rejected" or "cancelled" or "suppressed" or "failed")
        {
            return;
        }

        var site = store.Websites.Values.SingleOrDefault(x => x.Origin == delivery.Site)
            ?? throw new PermanentCommandException("The messaging website is disabled.");
        var profile = delivery.Provider;
        var protection = new ProtectedEmailOptions(delivery.Site);
        var batch = new ProtectedEmailBatch(job.Id, delivery.Content.Subject, delivery.Content.Text,
            [new EmailRecipient(job.Id.ToString("N"), delivery.Recipient)], delivery.Content.Html);
        var secret = profile.Credential != null && site.CredentialReferences.TryGetValue(profile.Credential, out var reference)
            ? config[reference] : null;
        var key = ProtectedMailKitBatchSender.BatchKey(protection, job.Id);
        try
        {
            if (profile.Username != null && string.IsNullOrEmpty(secret))
            {
                throw new InvalidOperationException("The SMTP credential is unavailable.");
            }
            var smtp = new SmtpOptions
            {
                Host = profile.Host,
                Port = profile.Port,
                FromAddress = profile.FromAddress,
                FromName = profile.FromName,
                Username = profile.Username,
                Password = secret,
                Security = profile.Security switch
                {
                    "Loopback" => SecureSocketOptions.None,
                    "Tls" => SecureSocketOptions.SslOnConnect,
                    "StartTls" => SecureSocketOptions.StartTls,
                    _ => throw new InvalidOperationException("Invalid SMTP security.")
                }
            };
            var prior = (await journal.ReadAsync(key, ct)).SingleOrDefault();
            if (prior?.State == EmailDeliveryState.Accepted)
            {
                await deliveries.RecordAsync(job.Id, "accepted", ct);
                return;
            }
            if (prior?.State is EmailDeliveryState.Sending or EmailDeliveryState.Rejected)
            {
                throw new PermanentCommandException("The recipient journal blocks submission.");
            }
            await deliveries.WaitForCapacityAsync(delivery, delivery.Purpose == MessagePurpose.Transactional ? site.TransactionalPerSecond : site.BulkPerSecond, ct);
            if (delivery.Purpose == MessagePurpose.Subscription)
            {
                if (profile.DkimCredential == null || !site.CredentialReferences.TryGetValue(profile.DkimCredential, out var dkimReference) ||
                    config[dkimReference] is not { Length: > 0 } signingKey)
                {
                    throw new InvalidOperationException("The DKIM key is unavailable.");
                }
                if (!await SubscriptionSender.SendAsync(delivery, smtp, signingKey, key, journal, deliveries, ct))
                {
                    return;
                }
            }
            else
            {
                if (!await deliveries.BeginSendAsync(job.Id, ct))
                {
                    return;
                }
                await new ProtectedMailKitBatchSender(smtp, protection, journal).SendAsync(batch, ct);
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            var record = (await journal.ReadAsync(key, ct)).SingleOrDefault();
            var state = record?.State switch
            {
                EmailDeliveryState.Accepted => "accepted",
                EmailDeliveryState.Rejected => "rejected",
                EmailDeliveryState.Sending => "uncertain",
                _ when item.AttemptCount >= item.MaxAttempts => "failed",
                _ => null
            };
            if (state != null)
            {
                await deliveries.RecordAsync(job.Id, state, ct);
            }
            if (state == "accepted")
            {
                return;
            }
            if (state is "uncertain" or "rejected" or "failed")
            {
                throw new PermanentCommandException("SMTP delivery stopped. Inspect the website delivery record.");
            }
            throw new IOException("SMTP submission deferred.");
        }

        await deliveries.RecordAsync(job.Id, "accepted", ct);
    }
}

using System.Threading.Channels;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Modules.GatewayConfig.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Wafish.Dashboard.Modules.GatewayConfig.Services;

/// <summary>
/// Defines how callers schedule configuration snapshots.
/// </summary>
public interface IConfigSnapshotScheduler
{
    /// <summary>
    /// Checks the conditions for queue snapshot.
    /// </summary>
    /// <param name="description">The description used for config snapshot scheduler.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    bool QueueSnapshot(string description, string? clientIp = null);

    /// <summary>
    /// Returns metrics for the current operation.
    /// </summary>
    ConfigSnapshotMetrics GetMetrics();
}

/// <summary>
/// Background snapshot scheduler for low-risk mutations.
/// It keeps request latency low while preserving configuration history asynchronously.
/// </summary>
public sealed class ConfigSnapshotScheduler : BackgroundService, IConfigSnapshotScheduler
{
    private readonly IConfigPersistenceService _persistenceService;
    private readonly ILogger<ConfigSnapshotScheduler> _logger;
    private readonly Channel<SnapshotJob> _queue;
    private int _queueLength;
    private long _enqueuedCount;
    private long _processedCount;
    private long _failedCount;
    private long _droppedCount;

    /// <summary>
    /// Creates an instance of <see cref="ConfigSnapshotScheduler"/> with the supplied inputs.
    /// </summary>
    /// <param name="persistenceService">The persistence service used for config snapshot scheduler.</param>
    /// <param name="options">The options that supply settings for config snapshot scheduler.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public ConfigSnapshotScheduler(
        IConfigPersistenceService persistenceService,
        IOptions<ConfigHistoryOptions> options,
        ILogger<ConfigSnapshotScheduler> logger)
    {
        _persistenceService = persistenceService;
        _logger = logger;
        var capacity = Math.Max(1, options.Value.SnapshotQueueCapacity);
        _queue = Channel.CreateBounded<SnapshotJob>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite
        });
    }

    /// <inheritdoc/>
    public bool QueueSnapshot(string description, string? clientIp = null)
    {
        if (!_queue.Writer.TryWrite(new SnapshotJob(description, clientIp)))
        {
            Interlocked.Increment(ref _droppedCount);
            _logger.LogWarning("Config snapshot queue is full; dropped snapshot request: {Description}", description);
            return false;
        }

        Interlocked.Increment(ref _queueLength);
        Interlocked.Increment(ref _enqueuedCount);
        return true;
    }

    /// <inheritdoc/>
    public ConfigSnapshotMetrics GetMetrics() => new(
        Math.Max(0, Volatile.Read(ref _queueLength)),
        Interlocked.Read(ref _enqueuedCount),
        Interlocked.Read(ref _processedCount),
        Interlocked.Read(ref _failedCount),
        Interlocked.Read(ref _droppedCount));

    /// <summary>
    /// Runs the pending config snapshot scheduler work and reports the result.
    /// </summary>
    /// <param name="stoppingToken">A token that cancels the operation.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            Interlocked.Decrement(ref _queueLength);

            try
            {
                await _persistenceService.SaveSnapshotAsync(job.Description, job.ClientIp);
                Interlocked.Increment(ref _processedCount);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failedCount);
                _logger.LogWarning(ex, "Failed to save queued config snapshot: {Description}", job.Description);
            }
        }
    }

    /// <summary>
    /// Stops config snapshot scheduler and waits for its work to finish.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the shutdown.</param>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _queue.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }

    /// <summary>
    /// Holds the settings that drive one scheduled configuration snapshot.
    /// </summary>
    /// <param name="Description">The description included in this snapshot job.</param>
    /// <param name="ClientIp">The client IP included in this snapshot job.</param>
    private sealed record SnapshotJob(string Description, string? ClientIp);
}

namespace Wafish.Dashboard.Modules.GatewayConfig.Models;

/// <summary>
/// Runtime metrics for the asynchronous configuration snapshot queue.
/// </summary>
/// <param name="QueueLength">The queue length included in this config snapshot metrics.</param>
/// <param name="EnqueuedCount">The enqueued count included in this config snapshot metrics.</param>
/// <param name="ProcessedCount">The processed count included in this config snapshot metrics.</param>
/// <param name="FailedCount">The failed count included in this config snapshot metrics.</param>
/// <param name="DroppedCount">The dropped count included in this config snapshot metrics.</param>
public sealed record ConfigSnapshotMetrics(
    int QueueLength,
    long EnqueuedCount,
    long ProcessedCount,
    long FailedCount,
    long DroppedCount);

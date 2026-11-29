using Wafish.Models;

namespace Wafish.Infrastructure.State;

/// <summary>
/// Manages in-memory circuit breaker state. Registered as a Singleton so that
/// middleware, controllers, warmup services, and other middleware (retry) all
/// share the same state without relying on static fields.
/// </summary>
public interface ICircuitStateStore
{
    /// <summary>
    /// Get an existing circuit or create a new one atomically.
    /// </summary>
    /// <param name="key">The key used for circuit state store.</param>
    /// <param name="factory">The factory used for circuit state store.</param>
    CircuitState GetOrAdd(string key, Func<string, CircuitState> factory);

    /// <summary>
    /// Try to get a circuit by its stable runtime key.
    /// </summary>
    /// <param name="key">The key used to find a matching value.</param>
    /// <param name="state">Receives the state when the operation succeeds.</param>
    bool TryGet(string key, out CircuitState? state);

    /// <summary>
    /// Whether the store contains the given key.
    /// </summary>
    /// <param name="key">The key used for circuit state store.</param>
    bool ContainsKey(string key);

    /// <summary>
    /// Current number of circuits.
    /// </summary>
    int Count { get; }

    /// <summary>
    /// Get all circuit entries as a snapshot list.
    /// </summary>
    IReadOnlyList<KeyValuePair<string, CircuitState>> GetAll();

    /// <summary>
    /// Remove a circuit by key.
    /// </summary>
    /// <param name="key">The key used for circuit state store.</param>
    bool TryRemove(string key);

    /// <summary>
    /// Remove circuits matching a cluster ID or UID.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="clusterUid">The stable identifier of the cluster, which persists through renames.</param>
    void RemoveForCluster(string clusterId, string? clusterUid);

    /// <summary>
    /// Reset all circuits to Closed state.
    /// </summary>
    void ResetAll();

    /// <summary>
    /// Rename cluster key snapshots after a cluster key change.
    /// </summary>
    /// <param name="oldClusterId">The old cluster ID used for circuit state store.</param>
    /// <param name="newClusterId">The new cluster ID used for circuit state store.</param>
    void RenameClusterKey(string oldClusterId, string newClusterId);

    /// <summary>
    /// Ensure a circuit entry exists for a cluster with CB enabled.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="cbConfig">The cb config used for circuit state store.</param>
    /// <param name="clusterUid">The stable identifier of the cluster, which persists through renames.</param>
    void EnsureCircuitExists(string clusterId, CircuitBreakerConfig cbConfig, string? clusterUid);

    /// <summary>
    /// Check if a specific circuit is open (used by retry middleware).
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="clusterUid">The stable identifier of the cluster, which persists through renames.</param>
    bool IsCircuitOpen(string clusterId, string? destinationId = null, string? clusterUid = null);

    /// <summary>
    /// Atomically determine whether a destination may receive a request, including a single HalfOpen probe.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="clusterUid">The stable identifier of the cluster, which persists through renames.</param>
    /// <param name="config">The optional config for this operation.</param>
    bool TryAcquire(
        string clusterId,
        string destinationId,
        string? clusterUid = null,
        CircuitBreakerConfig? config = null);

    /// <summary>
    /// Own the selected destination attempt until completion or cancellation.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="config">The config used for circuit state store.</param>
    CircuitAttempt? TryAcquireAttempt(string clusterId, string destinationId, CircuitBreakerConfig config);

    /// <summary>
    /// Record a completed destination attempt for rolling failure-ratio evaluation.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="failed">The failed used for circuit state store.</param>
    /// <param name="clusterUid">The stable identifier of the cluster, which persists through renames.</param>
    /// <param name="config">The optional config for this operation.</param>
    void RecordOutcome(
        string clusterId,
        string destinationId,
        bool failed,
        string? clusterUid = null,
        CircuitBreakerConfig? config = null);

    /// <summary>
    /// Get all circuits as DTO for dashboard display.
    /// </summary>
    IReadOnlyList<CircuitStateInfo> GetAllStateInfos();

    /// <summary>
    /// Remove stale closed circuits that haven't been accessed recently.
    /// </summary>
    /// <param name="threshold">The threshold used for circuit state store.</param>
    void CleanupStale(TimeSpan threshold);
}

/// <summary>
/// Completes at most once. Disposal releases an unfinished probe without recording an outcome.
/// </summary>
/// <param name="finish">The finish included in this circuit attempt.</param>
public sealed class CircuitAttempt(Action<bool?> finish) : IDisposable
{
    public bool IsRecoveryProbe { get; init; }
    private Action<bool?>? _finish = finish;

    /// <summary>
    /// Handles complete circuit attempt.
    /// </summary>
    /// <param name="failed">The failed used for circuit attempt.</param>
    public void Complete(bool failed) => Interlocked.Exchange(ref _finish, null)?.Invoke(failed);

    /// <inheritdoc/>
    public void Dispose() => Interlocked.Exchange(ref _finish, null)?.Invoke(null);
}

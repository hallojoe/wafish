using System.Collections.Concurrent;
using Wafish.Plugin.CircuitBreaker;
using Wafish.Models;
using Wafish.Storage;
using Wafish.Infrastructure.State;

namespace Wafish.Dashboard.Infrastructure.State;

/// <summary>
/// In-memory singleton implementation of <see cref="ICircuitStateStore"/>.
/// Replaces the static ConcurrentDictionary that was previously in CircuitBreakerMiddleware.
/// </summary>
public sealed class InMemoryCircuitStateStore : ICircuitStateStore, ICircuitRecoveryState
{
    private readonly ConcurrentDictionary<string, CircuitState> _circuits = new();
    private readonly TimeProvider _time;
    private readonly Random _random;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CircuitState, Timing> _timing = new();

    /// <summary>
    /// Creates an instance of <see cref="InMemoryCircuitStateStore"/> with the supplied inputs.
    /// </summary>
    public InMemoryCircuitStateStore() : this(TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates an instance of <see cref="InMemoryCircuitStateStore"/> with the supplied inputs.
    /// </summary>
    /// <param name="timeProvider">The clock used to measure time and schedule delays.</param>
    public InMemoryCircuitStateStore(TimeProvider timeProvider) : this(timeProvider, Random.Shared)
    {
    }

    /// <summary>
    /// Creates an instance of <see cref="InMemoryCircuitStateStore"/> with the supplied inputs.
    /// </summary>
    /// <param name="timeProvider">The clock used to measure time and schedule delays.</param>
    /// <param name="random">The random used for in memory circuit state store.</param>
    public InMemoryCircuitStateStore(TimeProvider timeProvider, Random random)
    {
        _time = timeProvider;
        _random = random;
    }

    /// <summary>
    /// Coordinates timing operations for the gateway runtime.
    /// </summary>
    private sealed class Timing
    {
        public DateTime OpenedAt, AccessedAt;
        public long Opened, Accessed;
        public TimeSpan RecoveryDelay;
        public Queue<long> Samples { get; } = new();
    }

    /// <summary>
    /// Handles open elapsed.
    /// </summary>
    /// <param name="state">The state used for in memory circuit state store.</param>
    private TimeSpan OpenElapsed(CircuitState state)
    {
        var timing = _timing.GetOrCreateValue(state);
        return timing.OpenedAt == state.OpenedAt && timing.OpenedAt != default
            ? _time.GetElapsedTime(timing.Opened) : _time.GetUtcNow().UtcDateTime - state.OpenedAt.ToUniversalTime();
    }

    /// <summary>
    /// Handles recovery delay.
    /// </summary>
    /// <param name="state">The state used for in memory circuit state store.</param>
    private TimeSpan RecoveryDelay(CircuitState state)
    {
        var timing = _timing.GetOrCreateValue(state);
        return timing.OpenedAt == state.OpenedAt && timing.OpenedAt != default
            ? timing.RecoveryDelay : state.RecoveryTimeout;
    }

    /// <summary>
    /// Handles touch in memory circuit state store.
    /// </summary>
    /// <param name="state">The state used for in memory circuit state store.</param>
    private void Touch(CircuitState state)
    {
        var timing = _timing.GetOrCreateValue(state);
        state.LastAccessedAt = timing.AccessedAt = _time.GetUtcNow().UtcDateTime;
        timing.Accessed = _time.GetTimestamp();
    }

    /// <summary>
    /// Handles open in memory circuit state store.
    /// </summary>
    /// <param name="state">The state used for in memory circuit state store.</param>
    private void Open(CircuitState state)
    {
        var timing = _timing.GetOrCreateValue(state);
        state.OpenedAt = timing.OpenedAt = _time.GetUtcNow().UtcDateTime;
        timing.Opened = _time.GetTimestamp();
        double jitter;
        lock (_random)
            jitter = state.RecoveryJitterSeconds == 0 ? 0 : _random.NextDouble() * state.RecoveryJitterSeconds;

        timing.RecoveryDelay = state.RecoveryTimeout + TimeSpan.FromSeconds(jitter);
    }
    private readonly object _stateLock = new();

    public int Count => _circuits.Count;

    /// <inheritdoc/>
    public CircuitState GetOrAdd(string key, Func<string, CircuitState> factory)
        => _circuits.GetOrAdd(key, factory);

    /// <inheritdoc/>
    public bool TryGet(string key, out CircuitState? state)
        => _circuits.TryGetValue(key, out state);

    /// <inheritdoc/>
    public bool ContainsKey(string key) => _circuits.ContainsKey(key);

    /// <inheritdoc/>
    public IReadOnlyList<KeyValuePair<string, CircuitState>> GetAll()
        => _circuits.ToList();

    /// <inheritdoc/>
    public bool TryRemove(string key) => _circuits.TryRemove(key, out _);

    /// <inheritdoc/>
    public void RemoveForCluster(string clusterId, string? clusterUid)
    {
        var keysToRemove = _circuits
            .Where(kv =>
                string.Equals(kv.Value.ClusterKeySnapshot, clusterId, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(clusterUid)
                    && string.Equals(kv.Value.ClusterUid, clusterUid, StringComparison.OrdinalIgnoreCase)))
            .Select(kv => kv.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            _circuits.TryRemove(key, out _);
        }
    }

    /// <inheritdoc/>
    public void ResetAll()
    {
        foreach (var kv in _circuits)
        {
            lock (kv.Value.SyncRoot)
            {
                ResetClosed(kv.Value);
            }
        }
    }

    /// <inheritdoc/>
    public void RenameClusterKey(string oldClusterId, string newClusterId)
    {
        foreach (var state in _circuits.Values)
        {
            if (!string.Equals(state.ClusterKeySnapshot, oldClusterId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            lock (_stateLock)
            {
                state.ClusterKeySnapshot = newClusterId;
            }
        }
    }

    /// <inheritdoc/>
    public void EnsureCircuitExists(string clusterId, CircuitBreakerConfig cbConfig, string? clusterUid)
    {
        var circuitKey = BuildCircuitKey(clusterUid, clusterId, null);
        var state = _circuits.GetOrAdd(circuitKey, _ => new CircuitState(cbConfig));

        lock (_stateLock)
        {
            state.ApplyConfig(cbConfig);
            state.ClusterUid = clusterUid ?? StableUid.FromKey("cluster", clusterId);
            state.ClusterKeySnapshot = clusterId;
            state.DestinationUid = "any";
            state.DestinationKeySnapshot = "any";
        }
    }

    /// <inheritdoc/>
    public bool IsCircuitOpen(string clusterId, string? destinationId = null, string? clusterUid = null)
    {
        var key = BuildCircuitKey(clusterUid, clusterId, destinationId);
        if (!_circuits.TryGetValue(key, out var state))
        {
            return false;
        }

        lock (state.SyncRoot)
        {
            return state.Status == CircuitStatus.Open && OpenElapsed(state) < RecoveryDelay(state);
        }
    }

    /// <inheritdoc/>
    public bool IsRecoveryProbeEligible(string clusterId, string destinationId)
    {
        if (!_circuits.TryGetValue(BuildCircuitKey(null, clusterId, destinationId), out var state))
        {
            return false;
        }

        lock (state.SyncRoot)
            return state.Status == CircuitStatus.HalfOpen || state.Status == CircuitStatus.Open && OpenElapsed(state) >= RecoveryDelay(state);
    }

    /// <inheritdoc/>
    public bool TryAcquire(
        string clusterId,
        string destinationId,
        string? clusterUid = null,
        CircuitBreakerConfig? config = null)
    {
        var key = BuildCircuitKey(clusterUid, clusterId, destinationId);
        var state = _circuits.GetOrAdd(key, _ => new CircuitState());
        lock (state.SyncRoot)
        {
            if (config != null)
            {
                state.ApplyConfig(config);
            }

            state.ClusterUid = clusterUid ?? StableUid.FromKey("cluster", clusterId);
            state.ClusterKeySnapshot = clusterId;
            state.DestinationUid = ResolveDestinationUid(destinationId);
            state.DestinationKeySnapshot = destinationId;
            Touch(state);
            if (state.Status == CircuitStatus.Open)
            {
                if (OpenElapsed(state) < RecoveryDelay(state))
                {
                    return false;
                }

                state.Generation++;
                state.Status = CircuitStatus.HalfOpen;
                state.HalfOpenRequests = 0;
            }

            if (state.Status == CircuitStatus.HalfOpen)
            {
                if (state.HalfOpenRequests >= state.MaxHalfOpenAttempts)
                {
                    return false;
                }

                state.HalfOpenRequests++;
            }

            return true;
        }
    }

    /// <inheritdoc/>
    public CircuitAttempt? TryAcquireAttempt(string clusterId, string destinationId, CircuitBreakerConfig config)
    {
        var key = BuildCircuitKey(null, clusterId, destinationId);
        lock (_stateLock)
        {
            if (!_circuits.ContainsKey(key) && _circuits.Count >= 10_000)
            {
                return null;
            }

            var state = _circuits.GetOrAdd(key, _ => new CircuitState());
            lock (state.SyncRoot)
            {
                if (!TryAcquire(clusterId, destinationId, config: config))
                {
                    return null;
                }

                state.ActiveAttempts++;
                var generation = state.Generation;
                var probe = state.Status == CircuitStatus.HalfOpen;
                return new CircuitAttempt(failed =>
                {
                    lock (state.SyncRoot)
                    {
                        state.ActiveAttempts--;
                        if (generation != state.Generation || !_circuits.TryGetValue(key, out var current) || !ReferenceEquals(current, state))
                        {
                            return;
                        }

                        if (failed.HasValue)
                        {
                            RecordOutcome(clusterId, destinationId, failed.Value, config: config);
                        }
                        else if (probe)
                        {
                            state.HalfOpenRequests = Math.Max(0, state.HalfOpenRequests - 1);
                        }
                    }
                })
                { IsRecoveryProbe = probe };
            }
        }
    }

    /// <inheritdoc/>
    public void RecordOutcome(
        string clusterId,
        string destinationId,
        bool failed,
        string? clusterUid = null,
        CircuitBreakerConfig? config = null)
    {
        var key = BuildCircuitKey(clusterUid, clusterId, destinationId);
        var state = _circuits.GetOrAdd(key, _ => new CircuitState());
        lock (state.SyncRoot)
        {
            if (config != null)
            {
                state.ApplyConfig(config);
            }

            var now = _time.GetUtcNow().UtcDateTime;
            Touch(state);
            if (state.Status == CircuitStatus.HalfOpen)
            {
                if (failed)
                {
                    state.Generation++;
                    state.Status = CircuitStatus.Open;
                    Open(state);
                    state.HalfOpenRequests = 0;
                }
                else
                {
                    ResetClosed(state);
                }

                return;
            }

            if (state.Status != CircuitStatus.Closed)
            {
                return;
            }

            state.Samples.Enqueue((now, failed));
            if (failed)
            {
                state.SampleFailures++;
            }

            var samples = _timing.GetOrCreateValue(state).Samples;
            samples.Enqueue(_time.GetTimestamp());

            while (state.Samples.TryPeek(out var sample) && samples.TryPeek(out var timestamp) && _time.GetElapsedTime(timestamp) > state.SamplingDuration)
            {
                state.Samples.Dequeue();
                samples.Dequeue();
                if (sample.Failed)
                {
                    state.SampleFailures--;
                }
            }

            state.ConsecutiveFailures = state.SampleFailures;
            if (state.Samples.Count >= state.MinimumThroughput &&
                (double)state.SampleFailures / state.Samples.Count >= state.FailureRatio)
            {
                state.Generation++;
                state.Status = CircuitStatus.Open;
                Open(state);
            }
        }
    }

    /// <summary>
    /// Resets closed so the next operation starts with fresh state.
    /// </summary>
    /// <param name="state">The state used for in memory circuit state store.</param>
    private void ResetClosed(CircuitState state)
    {
        state.Generation++;
        state.Status = CircuitStatus.Closed;
        state.ConsecutiveFailures = 0;
        state.HalfOpenRequests = 0;
        state.SampleFailures = 0;
        state.Samples.Clear();
        _timing.GetOrCreateValue(state).Samples.Clear();
    }

    /// <inheritdoc/>
    public IReadOnlyList<CircuitStateInfo> GetAllStateInfos()
    {
        return _circuits.Select(kv => new CircuitStateInfo
        {
            Key = kv.Key,
            ClusterUid = kv.Value.ClusterUid,
            ClusterKeySnapshot = kv.Value.ClusterKeySnapshot,
            DestinationUid = kv.Value.DestinationUid,
            DestinationKeySnapshot = kv.Value.DestinationKeySnapshot,
            Status = kv.Value.Status.ToString(),
            ConsecutiveFailures = kv.Value.ConsecutiveFailures,
            FailureThreshold = kv.Value.FailureThreshold,
            RecoveryTimeout = kv.Value.RecoveryTimeout,
            RecoveryTimeoutSeconds = (int)kv.Value.RecoveryTimeout.TotalSeconds,
            HalfOpenRequests = kv.Value.HalfOpenRequests,
            MaxHalfOpenAttempts = kv.Value.MaxHalfOpenAttempts,
            OpenedAt = kv.Value.OpenedAt == DateTime.MinValue ? null : kv.Value.OpenedAt,
            LastAccessedAt = kv.Value.LastAccessedAt
        }).ToList();
    }

    /// <inheritdoc/>
    public void CleanupStale(TimeSpan threshold)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        lock (_stateLock)
        {
            foreach (var pair in _circuits)
            {
                lock (pair.Value.SyncRoot)
                {
                    if (pair.Value.ActiveAttempts == 0 && pair.Value.Status == CircuitStatus.Closed && (_timing.TryGetValue(pair.Value, out var timing) && timing.AccessedAt == pair.Value.LastAccessedAt
                        ? _time.GetElapsedTime(timing.Accessed) : now - pair.Value.LastAccessedAt.ToUniversalTime()) > threshold)
                    {
                        _circuits.TryRemove(pair.Key, out _);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Acquires the internal lock for state mutations. Use sparingly.
    /// </summary>
    /// <param name="action">The action used for in memory circuit state store.</param>
    /// <param name="state">The state used for in memory circuit state store.</param>
    internal void Lock(Action<CircuitState> action, CircuitState state)
    {
        lock (_stateLock)
        {
            action(state);
        }
    }

    // ---- Static helpers (pure functions, safe to keep static) ----

    /// <summary>
    /// Builds circuit key from the supplied inputs.
    /// </summary>
    /// <param name="clusterUid">The stable identifier of the cluster, which persists through renames.</param>
    /// <param name="clusterKey">The cluster key used for in memory circuit state store.</param>
    /// <param name="destinationKey">The destination key used for in memory circuit state store.</param>
    internal static string BuildCircuitKey(string? clusterUid, string clusterKey, string? destinationKey)
    {
        var resolvedClusterUid = string.IsNullOrWhiteSpace(clusterUid)
            ? StableUid.FromKey("cluster", clusterKey) : clusterUid;
        return $"{resolvedClusterUid}:{ResolveDestinationUid(destinationKey)}";
    }

    /// <summary>
    /// Resolves destination UID using the available inputs.
    /// </summary>
    /// <param name="destinationKey">The destination key used for in memory circuit state store.</param>
    internal static string ResolveDestinationUid(string? destinationKey)
        => string.IsNullOrWhiteSpace(destinationKey) ? "any" : StableUid.FromKey("destination", destinationKey);

    /// <summary>
    /// Reads the supplied input as circuit key.
    /// </summary>
    /// <param name="key">The key to parse.</param>
    internal static (string ClusterId, string? DestinationId) ParseCircuitKey(string key)
    {
        var lastColon = key.LastIndexOf(':');
        if (lastColon < 0)
        {
            return (key, null);
        }

        var cluster = key[..lastColon];
        var dest = key[(lastColon + 1)..];
        return dest == "any" ? (cluster, null) : (cluster, dest);
    }
}

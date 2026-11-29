using System.Collections.Concurrent;
using Wafish.Models;
using Microsoft.Extensions.Primitives;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Single source of truth for proxy configuration. Replaces YARP's <c>InMemoryConfigProvider</c>
/// and the former shadow <c>GatewayDynamicConfig</c> state.
/// <para>
/// Reads are lock-free (a <c>volatile</c> reference to an immutable snapshot). Writes build a new
/// snapshot and swap it atomically via <see cref="ApplySnapshot"/>, then signal YARP through a
/// fresh change token. Heartbeats live in a separate concurrent map so they never trigger a YARP reload.
/// </para>
/// </summary>
public sealed class WafishProxyConfigProvider : IProxyConfigProvider
{
    private volatile WafishProxyConfig _current;
    private CancellationTokenSource _changeTokenSource = new();
    private readonly ConcurrentDictionary<string, DateTime> _heartbeats = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _swapLock = new();

    // Heartbeat cleanup: remove entries for clusters no longer in current config
    private static readonly TimeSpan MaxHeartbeatAge = TimeSpan.FromHours(2);
    private DateTime _lastHeartbeatCleanup = DateTime.Now;
    private static readonly TimeSpan HeartbeatCleanupInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Initializes the provider with static routes/clusters from configuration.
    /// </summary>
    /// <param name="initialRoutes">The initial routes used for Wafish proxy config provider.</param>
    /// <param name="initialClusters">The initial clusters used for Wafish proxy config provider.</param>
    public WafishProxyConfigProvider(
        IReadOnlyList<RouteConfig> initialRoutes,
        IReadOnlyList<ClusterConfig> initialClusters)
    {
        var normalizedRoutes = initialRoutes.Select(r => r.Order == null ? r with { Order = int.MaxValue } : r).ToList();

        var dynRoutes = normalizedRoutes.Select(r => new DynamicRouteConfig
        {
            Config = r,
            Source = "config",
            CreatedBy = "appsettings.json"
        }).ToList();

        var dynClusters = initialClusters.Select(c => new DynamicClusterConfig
        {
            Config = c,
            Source = "config",
            CreatedBy = "appsettings.json"
        }).ToList();

        _current = new WafishProxyConfig
        {
            Routes = normalizedRoutes,
            Clusters = initialClusters,
            DynamicRoutes = dynRoutes,
            DynamicClusters = dynClusters,
            ChangeToken = new CancellationChangeToken(_changeTokenSource.Token),
            Version = 0
        };
    }

    /// <summary>
    /// Current immutable snapshot.
    /// </summary>
    internal WafishProxyConfig Current => _current;

    /// <inheritdoc />
    public IProxyConfig GetConfig() => _current;

    /// <summary>
    /// Get all current routes (lock-free).
    /// </summary>
    public IReadOnlyList<RouteConfig> GetRoutes() => _current.Routes;

    /// <summary>
    /// Get all current clusters (lock-free).
    /// </summary>
    public IReadOnlyList<ClusterConfig> GetClusters() => _current.Clusters;

    /// <summary>
    /// Get a single cluster by id (lock-free).
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    public ClusterConfig? GetCluster(string clusterId)
        => _current.Clusters.FirstOrDefault(c =>
            string.Equals(c.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Build a <see cref="GatewayDynamicConfig"/> view for dashboard/middleware consumption (lock-free).
    /// Heartbeats are merged from the concurrent map.
    /// </summary>
    public GatewayDynamicConfig? GetDynamicConfig()
    {
        var snap = _current;
        return new GatewayDynamicConfig
        {
            Version = snap.Version,
            LastModified = DateTime.Now,
            Routes = snap.DynamicRoutes.ToList(),
            Clusters = snap.DynamicClusters.Select(c =>
            {
                if (_heartbeats.TryGetValue(c.Config.ClusterId ?? string.Empty, out var hb))
                {
                    c.LastHeartbeat = hb;
                }

                return c;
            }).ToList()
        };
    }

    /// <summary>
    /// Build a new snapshot from dynamic records, keeping native config references aliased so that
    /// YARP and the dashboard observe identical data.
    /// </summary>
    /// <param name="dynRoutes">The dyn routes used for Wafish proxy config provider.</param>
    /// <param name="dynClusters">The dyn clusters used for Wafish proxy config provider.</param>
    /// <param name="version">The revision to read, validate, or assign.</param>
    internal WafishProxyConfig CreateSnapshot(
        IReadOnlyList<DynamicRouteConfig> dynRoutes,
        IReadOnlyList<DynamicClusterConfig> dynClusters,
        long version)
    {
        return new WafishProxyConfig
        {
            Routes = dynRoutes.Select(r => r.Config).ToList(),
            Clusters = dynClusters.Select(c => c.Config).ToList(),
            DynamicRoutes = dynRoutes,
            DynamicClusters = dynClusters,
            ChangeToken = new CancellationChangeToken(_changeTokenSource.Token),
            Version = version
        };
    }

    /// <summary>
    /// Atomically swap the snapshot and signal YARP to reload.
    /// </summary>
    /// <param name="snapshot">The snapshot used for Wafish proxy config provider.</param>
    internal void ApplySnapshot(WafishProxyConfig snapshot)
    {
        CancellationTokenSource oldSource;
        lock (_swapLock)
        {
            var newSource = new CancellationTokenSource();
            var withToken = new WafishProxyConfig
            {
                Routes = snapshot.Routes,
                Clusters = snapshot.Clusters,
                DynamicRoutes = snapshot.DynamicRoutes,
                DynamicClusters = snapshot.DynamicClusters,
                ChangeToken = new CancellationChangeToken(newSource.Token),
                Version = snapshot.Version
            };

            oldSource = _changeTokenSource;
            _changeTokenSource = newSource;
            _current = withToken;
        }

        oldSource.Cancel();
        oldSource.Dispose();
    }

    /// <summary>
    /// Update heartbeat for a cluster (lock-free, no YARP reload).
    /// Also performs periodic cleanup of stale heartbeat entries.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    public bool UpdateHeartbeat(string clusterId)
    {
        if (string.IsNullOrWhiteSpace(clusterId))
        {
            return false;
        }

        _heartbeats[clusterId] = DateTime.Now;

        // Periodic cleanup: remove heartbeat entries for clusters not in current config
        // or entries older than MaxHeartbeatAge
        var now = DateTime.Now;
        if (now - _lastHeartbeatCleanup > HeartbeatCleanupInterval)
        {
            _lastHeartbeatCleanup = now;
            var activeClusterIds = new HashSet<string>(
                _current.Clusters.Select(c => c.ClusterId ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);

            foreach (var kvp in _heartbeats)
            {
                // Remove if cluster no longer exists in config OR entry is too old
                if (!activeClusterIds.Contains(kvp.Key) || now - kvp.Value > MaxHeartbeatAge)
                {
                    _heartbeats.TryRemove(kvp.Key, out _);
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Rebuild and apply a snapshot from a mutable working set of dynamic records, then signal YARP.
    /// The native config of each dynamic record becomes the YARP config (aliased reference).
    /// </summary>
    /// <param name="dynRoutes">The dyn routes used for Wafish proxy config provider.</param>
    /// <param name="dynClusters">The dyn clusters used for Wafish proxy config provider.</param>
    /// <param name="version">The revision to read, validate, or assign.</param>
    public void ApplyFromDynamic(
        IReadOnlyList<DynamicRouteConfig> dynRoutes,
        IReadOnlyList<DynamicClusterConfig> dynClusters,
        long version)
    {
        var routesCopy = dynRoutes.ToList();
        var clustersCopy = dynClusters.ToList();
        ApplySnapshot(CreateSnapshot(routesCopy, clustersCopy, version));
    }

    /// <summary>
    /// Compatibility shim mirroring YARP's <c>InMemoryConfigProvider.Update</c>. Replaces the native
    /// route/cluster lists while keeping existing dynamic metadata records aligned by id. New native
    /// entries get a fresh dynamic record; dynamic records without a matching native entry are dropped.
    /// </summary>
    /// <param name="routes">The routes used for Wafish proxy config provider.</param>
    /// <param name="clusters">The clusters used for Wafish proxy config provider.</param>
    public void Update(IReadOnlyList<RouteConfig> routes, IReadOnlyList<ClusterConfig> clusters)
    {
        var snap = _current;
        var routeMeta = snap.DynamicRoutes.ToDictionary(r => r.Config.RouteId ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        var clusterMeta = snap.DynamicClusters.ToDictionary(c => c.Config.ClusterId ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        var dynRoutes = new List<DynamicRouteConfig>(routes.Count);

        foreach (var r in routes)
        {
            var normalized = r.Order == null ? r with { Order = int.MaxValue } : r;
            var id = r.RouteId ?? string.Empty;
            if (routeMeta.TryGetValue(id, out var meta))
            {
                meta.Config = normalized;
                dynRoutes.Add(meta);
            }
            else
            {
                dynRoutes.Add(new DynamicRouteConfig { Config = normalized });
            }
        }

        var dynClusters = new List<DynamicClusterConfig>(clusters.Count);

        foreach (var c in clusters)
        {
            var id = c.ClusterId ?? string.Empty;
            if (clusterMeta.TryGetValue(id, out var meta))
            {
                meta.Config = c;
                dynClusters.Add(meta);
            }
            else
            {
                dynClusters.Add(new DynamicClusterConfig { Config = c });
            }
        }

        ApplySnapshot(CreateSnapshot(dynRoutes, dynClusters, _current.Version + 1));
    }
}

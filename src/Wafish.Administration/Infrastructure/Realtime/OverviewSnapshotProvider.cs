using Wafish.Dashboard.Modules.Dashboard.Services;
using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Wafish.Plugin.ProxyLog.Models;
using Wafish.Plugin.ProxyLog.Services;
using Wafish.Services.ProxyConfigHealth;
using Microsoft.Extensions.Logging;

namespace Wafish.Dashboard.Infrastructure.Realtime;

/// <summary>
/// Shared builder for <see cref="OverviewSnapshot"/>. Used by both the
/// SignalR <see cref="OverviewBroadcastService"/> and the HTTP fallback
/// endpoint (<c>GET api/overview/snapshot</c>) so both paths serve identical data.
/// </summary>
public interface IOverviewSnapshotProvider
{
    /// <summary>
    /// Returns snapshot for the current operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<OverviewSnapshot> GetSnapshotAsync(CancellationToken ct = default);
}

/// <summary>
/// Builds the gateway state used in the administration overview.
/// </summary>
public sealed class OverviewSnapshotProvider : IOverviewSnapshotProvider
{
    private static readonly TimeSpan TrafficWindow = TimeSpan.FromSeconds(60);

    private readonly IDashboardClusterQueryService _clusterQuery;
    private readonly IDashboardRouteQueryService _routeQuery;
    private readonly IDashboardInfoQueryService _infoQuery;
    private readonly IProxyLogStore _logStore;
    private readonly IProxyConfigErrorStore _errorStore;
    private readonly ILogger<OverviewSnapshotProvider> _logger;

    /// <summary>
    /// Creates an instance of <see cref="OverviewSnapshotProvider"/> with the supplied inputs.
    /// </summary>
    /// <param name="clusterQuery">The cluster query used for overview snapshot provider.</param>
    /// <param name="routeQuery">The route query used for overview snapshot provider.</param>
    /// <param name="infoQuery">The info query used for overview snapshot provider.</param>
    /// <param name="logStore">The log store used for overview snapshot provider.</param>
    /// <param name="errorStore">The error store used for overview snapshot provider.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public OverviewSnapshotProvider(
        IDashboardClusterQueryService clusterQuery,
        IDashboardRouteQueryService routeQuery,
        IDashboardInfoQueryService infoQuery,
        IProxyLogStore logStore,
        IProxyConfigErrorStore errorStore,
        ILogger<OverviewSnapshotProvider> logger)
    {
        _clusterQuery = clusterQuery;
        _routeQuery = routeQuery;
        _infoQuery = infoQuery;
        _logStore = logStore;
        _errorStore = errorStore;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<OverviewSnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        await Task.Yield();

        // --- Cluster + health distribution (cluster-level, not destination-level) ---
        int clusterCount = 0, healthyCount = 0, unknownCount = 0, unhealthyCount = 0;

        try
        {
            var clusters = _clusterQuery.GetClusters();
            clusterCount = clusters.Count;

            foreach (var c in clusters)
            {
                if (c.UnhealthyCount > 0)
                {
                    unhealthyCount++;
                }
                else if (c.HealthyCount > 0)
                {
                    healthyCount++;
                }
                else
                {
                    unknownCount++;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to query clusters for overview snapshot");
        }

        // --- Route count ---
        int routeCount = 0;

        try
        {
            routeCount = _routeQuery.GetRoutes().Count;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to query routes for overview snapshot");
        }

        // --- System metrics ---
        double cpuUsage = 0;
        long memoryMb = 0;
        int gcCount = 0, threadCount = 0;

        try
        {
            var info = _infoQuery.GetInfo();
            cpuUsage = info.CpuUsage;
            memoryMb = (long)info.MemoryMb;
            gcCount = info.GcCount;
            threadCount = info.ThreadCount;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to query system info for overview snapshot");
        }

        // --- QPS + top errors + slow clusters (from proxy log store) ---
        double currentQps = 0;
        List<OverviewErrorRoute> topErrorRoutes = new();
        List<OverviewSlowCluster> topSlowClusters = new();

        try
        {
            var snapshot = _logStore.GetRecent(500);
            var cutoff = DateTime.Now - TrafficWindow;
            var relevantEntries = new List<LogEntry>();

            foreach (var entry in snapshot.Entries)
            {
                if (entry.EventType == LogEventType.ProxyResponse && entry.Timestamp >= cutoff)
                {
                    relevantEntries.Add(entry);
                }
            }

            if (relevantEntries.Count > 0)
            {
                currentQps = Math.Round(relevantEntries.Count / TrafficWindow.TotalSeconds, 2);

                // Top error routes (by error count in the last 60s window)
                topErrorRoutes = relevantEntries
                    .Where(e => e.StatusCode >= 400)
                    .GroupBy(e => e.RouteId ?? "unknown")
                    .Select(g => new
                    {
                        RouteId = g.Key,
                        ErrorCount = g.Count(),
                        TotalCount = relevantEntries.Count(e => (e.RouteId ?? "unknown") == g.Key)
                    })
                    .Where(r => r.ErrorCount > 0)
                    .OrderByDescending(r => r.ErrorCount)
                    .Take(5)
                    .Select(r => new OverviewErrorRoute
                    {
                        RouteId = r.RouteId,
                        ErrorCount = r.ErrorCount,
                        ErrorRate = r.TotalCount > 0
                            ? Math.Round((double)r.ErrorCount / r.TotalCount * 100, 1)
                            : 0
                    })
                    .ToList();

                // Top slow clusters (by P99 latency in the last 60s window)
                topSlowClusters = relevantEntries
                    .Where(e => e.ElapsedMs.HasValue)
                    .GroupBy(e => e.ClusterId ?? "unknown")
                    .Select(g =>
                    {
                        var latencies = g.Select(e => e.ElapsedMs!.Value).OrderBy(x => x).ToList();
                        return new OverviewSlowCluster
                        {
                            ClusterId = g.Key,
                            AvgLatency = Math.Round(latencies.Average(), 1),
                            P99Latency = CalculateP99(latencies)
                        };
                    })
                    .OrderByDescending(c => c.P99Latency)
                    .Take(5)
                    .ToList();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to compute traffic metrics for overview snapshot");
        }

        // --- Proxy config apply health (from IProxyConfigErrorStore) ---
        ProxyConfigHealthSnapshot? proxyConfigHealth = null;

        try
        {
            proxyConfigHealth = _errorStore.GetHealth();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read proxy config health for overview snapshot");
        }

        return new OverviewSnapshot
        {
            ClusterCount = clusterCount,
            RouteCount = routeCount,
            HealthyCount = healthyCount,
            UnknownCount = unknownCount,
            UnhealthyCount = unhealthyCount,
            CurrentQps = currentQps,
            CpuUsage = cpuUsage,
            MemoryMb = memoryMb,
            GcCount = gcCount,
            ThreadCount = threadCount,
            TopErrorRoutes = topErrorRoutes,
            TopSlowClusters = topSlowClusters,
            ProxyConfigHealth = proxyConfigHealth,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }

    /// <summary>
    /// Calculates p99 from the supplied inputs.
    /// </summary>
    /// <param name="sorted">The sorted used for overview snapshot provider.</param>
    private static double CalculateP99(List<double> sorted)
    {
        if (sorted.Count == 0)
        {
            return 0;
        }

        if (sorted.Count == 1)
        {
            return sorted[0];
        }

        var idx = 0.99 * (sorted.Count - 1);
        var lower = (int)Math.Floor(idx);
        var upper = (int)Math.Ceiling(idx);
        if (lower == upper)
        {
            return sorted[lower];
        }

        return sorted[lower] + (sorted[upper] - sorted[lower]) * (idx - lower);
    }
}

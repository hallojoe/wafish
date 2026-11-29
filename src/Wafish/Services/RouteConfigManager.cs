using Wafish.Models;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// All route CRUD operations on the dynamic config working set. Thread-safe via a shared
/// <see cref="SemaphoreSlim"/> (shared with the cluster config manager).
/// Lock/publish/persist plumbing is delegated to <see cref="ConfigManagerBase"/>.
/// </summary>
internal class RouteConfigManager : ConfigManagerBase, IRouteConfigManager
{
    private readonly ILogger<RouteConfigManager> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RouteConfigManager"/> class.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="semaphore">The semaphore.</param>
    /// <param name="persister">The persister.</param>
    /// <param name="publisher">The publisher.</param>
    /// <param name="auditLog">The audit log.</param>
    /// <param name="logger">The logger.</param>
    public RouteConfigManager(
        DynamicConfigState state,
        SemaphoreSlim semaphore,
        IDynamicConfigPersister persister,
        IDynamicConfigPublisher publisher,
        IConfigChangeAuditLog auditLog,
        ILogger<RouteConfigManager> logger)
        : base(state, semaphore, persister, publisher, auditLog)
    {
        _logger = logger;
    }

    /// <summary>
    /// Records persist error through the host logger.
    /// </summary>
    /// <param name="ex">The exception that caused the failure.</param>
    /// <param name="operationName">The operation name used for route config manager.</param>
    /// <param name="targetName">The target name used for route config manager.</param>
    protected override void LogPersistError(Exception ex, string operationName, string? targetName)
    {
        _logger.LogError(ex, "Failed to persist route operation '{Operation}' for '{Target}'",
            operationName, targetName);
    }

    #region TryAddRoute

    /// <summary>
    /// Tries the add route.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="source">The source.</param>
    /// <param name="createdBy">The created by.</param>
    /// <param name="cancellationToken">Cancels work before persistence starts.</param>
    /// <returns>A Task.</returns>
    public async Task<RouteOperationResult> TryAddRoute(
    RegisterRouteRequest request,
    string source = "dynamic",
    string? createdBy = null, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithLockAsync("AddOrUpdateRoute", request.RouteName, config =>
        {
            if (config.Clusters.Any(c => c.Config.Destinations?.Values.Any(DynamicYarpConfigService.HasLease) == true &&
                (string.Equals(c.Config.ClusterId, request.ClusterName, StringComparison.OrdinalIgnoreCase) ||
                 config.Routes.Any(r => r.Config.ClusterId == c.Config.ClusterId && string.Equals(r.Config.RouteId, request.RouteName, StringComparison.OrdinalIgnoreCase)))))
            {
                return Task.FromResult(new RouteOperationResult(false, "Leased registrations require instance ownership."));
            }

            var routeConfig = new RouteConfig
            {
                RouteId = request.RouteName,
                ClusterId = request.ClusterName,
                Match = new RouteMatch { Path = request.MatchPath },
                Order = request.Order ?? int.MaxValue,
                Transforms = request.Transforms?.Select(t => (IReadOnlyDictionary<string, string>)t).ToList()
            };

            var dynRoute = config.Routes.FirstOrDefault(r =>
                string.Equals(r.Config.RouteId, request.RouteName, StringComparison.OrdinalIgnoreCase));

            bool isNew;
            if (dynRoute == null)
            {
                dynRoute = new DynamicRouteConfig
                {
                    Config = routeConfig,
                    ClusterUid = DynamicConfigState.ResolveClusterUid(config, request.ClusterName),
                    Source = source,
                    CreatedAt = DateTime.Now,
                    CreatedBy = createdBy
                };
                config.Routes.Add(dynRoute);
                isNew = true;
            }
            else
            {
                dynRoute.Config = routeConfig;
                dynRoute.ClusterUid = DynamicConfigState.ResolveClusterUid(config, request.ClusterName);
                if (!string.IsNullOrEmpty(source) && source != dynRoute.Source)
                {
                    dynRoute.Source = source;
                    dynRoute.CreatedBy = createdBy;
                }
                isNew = false;
            }

            // Cluster: create or update
            var dynCluster = config.Clusters.FirstOrDefault(c =>
                string.Equals(c.Config.ClusterId, request.ClusterName, StringComparison.OrdinalIgnoreCase));

            if (dynCluster == null)
            {
                var destKey = request.UseIpIsolation && !string.IsNullOrWhiteSpace(request.ClientIp)
                    ? $"ip-{request.ClientIp.Replace(".", "-")}"
                    : "d1";
                var clusterConfig = new ClusterConfig
                {
                    ClusterId = request.ClusterName,
                    Destinations = new Dictionary<string, DestinationConfig>
                    {
                        [destKey] = new() { Address = request.DestinationAddress }
                    },
                    LoadBalancingPolicy = request.UseIpIsolation && !string.IsNullOrWhiteSpace(request.ClientIp) ? "IpBased" : null
                };
                dynCluster = new DynamicClusterConfig
                {
                    Config = clusterConfig,
                    Source = source,
                    CreatedAt = DateTime.Now,
                    CreatedBy = createdBy
                };
                config.Clusters.Add(dynCluster);
            }
            else if (!string.IsNullOrWhiteSpace(request.DestinationAddress) && !request.UseIpIsolation)
            {
                var dests = dynCluster.Config.Destinations?.ToDictionary(d => d.Key, d => d.Value)
                            ?? new Dictionary<string, DestinationConfig>();
                dests["d1"] = new DestinationConfig { Address = request.DestinationAddress };
                dynCluster.Config = dynCluster.Config with { Destinations = dests };
            }

            var action = isNew ? "registered" : "updated";
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Route '{RouteName}' {Action} ({MatchPath} -> {Address})",
                    request.RouteName, action, request.MatchPath, request.DestinationAddress);
            }
            AuditLog.RecordSuccess(
                isNew ? "AddRoute" : "UpdateRoute",
                request.RouteName,
                createdBy, null,
                new { clusterId = request.ClusterName, matchPath = request.MatchPath },
                new { clusterId = request.ClusterName, matchPath = request.MatchPath, destination = request.DestinationAddress });
            return Task.FromResult(new RouteOperationResult(true, $"Route '{request.RouteName}' {action}"));
        }, cancellationToken);
    }

    #endregion

    #region TryAddRouteConfig (full native config)

    /// <summary>
    /// Tries the add route config.
    /// </summary>
    /// <param name="route">The route.</param>
    /// <param name="source">The source.</param>
    /// <param name="createdBy">The created by.</param>
    /// <param name="cancellationToken">Cancels work before persistence starts.</param>
    /// <returns>A Task.</returns>
    public async Task<RouteOperationResult> TryAddRouteConfig(
    RouteConfig route,
    string source = "dashboard",
    string? createdBy = "dashboard-user", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(route.RouteId))
        {
            return new RouteOperationResult(false, "Route ID cannot be empty");
        }

        return await ExecuteWithLockAsync("AddOrUpdateRoute", route.RouteId, config =>
        {
            var dynRoute = config.Routes.FirstOrDefault(r =>
                string.Equals(r.Config.RouteId, route.RouteId, StringComparison.OrdinalIgnoreCase));

            bool isNew;
            if (dynRoute == null)
            {
                dynRoute = new DynamicRouteConfig
                {
                    Config = route,
                    ClusterUid = DynamicConfigState.ResolveClusterUid(config, route.ClusterId),
                    Source = source,
                    CreatedAt = DateTime.Now,
                    CreatedBy = createdBy
                };
                config.Routes.Add(dynRoute);
                isNew = true;
            }
            else
            {
                dynRoute.Config = route;
                dynRoute.ClusterUid = DynamicConfigState.ResolveClusterUid(config, route.ClusterId);
                if (!string.IsNullOrEmpty(source) && source != dynRoute.Source)
                {
                    dynRoute.Source = source;
                    dynRoute.CreatedBy = createdBy;
                }
                isNew = false;
            }

            // Normalize comma-delimited transform values
            for (var ri = 0; ri < config.Routes.Count; ri++)
            {
                config.Routes[ri].Config = DynamicYarpConfigHelpers.NormalizeTransforms(config.Routes[ri].Config);
            }

            var action = isNew ? "registered" : "updated";
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Route '{RouteId}' {Action} via full config", route.RouteId, action);
            }
            AuditLog.RecordSuccess(
                isNew ? "AddRoute" : "UpdateRoute",
                route.RouteId,
                createdBy, null,
                new { clusterId = route.ClusterId },
                new { clusterId = route.ClusterId, matchPath = route.Match?.Path, order = route.Order });
            return Task.FromResult(new RouteOperationResult(true, $"Route '{route.RouteId}' {action}"));
        }, cancellationToken);
    }


    #endregion

    #region TryRemoveRoute

    /// <summary>
    /// Tries the remove route.
    /// </summary>
    /// <param name="routeName">The route name.</param>
    /// <param name="clientIp">The client ip.</param>
    /// <param name="removeOrphanedCluster">If true, remove orphaned cluster.</param>
    /// <param name="cancellationToken">Cancels work before persistence starts.</param>
    /// <returns>A Task.</returns>
    public async Task<RouteOperationResult> TryRemoveRoute(string routeName, string? clientIp = null, bool removeOrphanedCluster = true, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(routeName))
        {
            return new RouteOperationResult(false, "Route name cannot be empty");
        }

        return await ExecuteWithLockAsync("RemoveRoute", routeName, config =>
        {
            var dynRoute = config.Routes.FirstOrDefault(r =>
                string.Equals(r.Config.RouteId, routeName, StringComparison.OrdinalIgnoreCase));
            if (dynRoute == null)
            {
                AuditLog.RecordFailure("RemoveRoute", routeName, $"Route '{routeName}' not found");
                return Task.FromResult(new RouteOperationResult(false, $"Route '{routeName}' not found"));
            }

            var clusterId = dynRoute.Config.ClusterId;
            if (config.Clusters.Any(c => c.Config.ClusterId == clusterId && c.Config.Destinations?.Values.Any(DynamicYarpConfigService.HasLease) == true))
            {
                return Task.FromResult(new RouteOperationResult(false, "Leased registrations require instance ownership."));
            }

            // IP isolation: only remove the matching destination
            if (!string.IsNullOrWhiteSpace(clientIp) && clusterId != null)
            {
                var dynCluster = config.Clusters.FirstOrDefault(c =>
                    string.Equals(c.Config.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
                if (dynCluster != null)
                {
                    var destKey = $"ip-{clientIp.Replace(".", "-")}";
                    var dests = dynCluster.Config.Destinations?.ToDictionary(d => d.Key, d => d.Value)
                                ?? new Dictionary<string, DestinationConfig>();
                    if (dests.Remove(destKey))
                    {
                        if (dests.Count == 0)
                        {
                            config.Routes.RemoveAll(r =>
                                string.Equals(r.Config.RouteId, routeName, StringComparison.OrdinalIgnoreCase));
                            config.Clusters.RemoveAll(c =>
                                string.Equals(c.Config.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
                            if (_logger.IsEnabled(LogLevel.Debug))
                            {
                                _logger.LogDebug(
                                    "IP isolation: removed last destination from cluster '{ClusterId}', cluster removed",
                                    clusterId);
                            }
                            return Task.FromResult(new RouteOperationResult(true,
                                $"Cluster '{clusterId}' removed (no destinations left after IP removal)"));
                        }
                        dynCluster.Config = dynCluster.Config with { Destinations = dests };
                    }
                }

                config.Routes.RemoveAll(r =>
                    string.Equals(r.Config.RouteId, routeName, StringComparison.OrdinalIgnoreCase));
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug(
                        "IP isolation: removed route '{RouteName}' and destination for IP '{ClientIp}' from cluster '{ClusterId}'",
                        routeName, clientIp, clusterId);
                }
                return Task.FromResult(new RouteOperationResult(true,
                    $"Destination for IP '{clientIp}' removed from cluster '{clusterId}'"));
            }

            // Normal: delete route and optionally the orphaned cluster
            config.Routes.RemoveAll(r =>
                string.Equals(r.Config.RouteId, routeName, StringComparison.OrdinalIgnoreCase));

            if (removeOrphanedCluster && clusterId != null)
            {
                var orphaned = !config.Routes.Any(r =>
                    string.Equals(r.Config.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
                if (orphaned)
                {
                    config.Clusters.RemoveAll(c =>
                        string.Equals(c.Config.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
                }
            }

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Route '{RouteName}' deleted", routeName);
            }
            AuditLog.RecordSuccess("RemoveRoute", routeName, null, null,
                new { clusterId, matchPath = dynRoute.Config.Match?.Path });
            return Task.FromResult(new RouteOperationResult(true, $"Route '{routeName}' deleted"));
        }, cancellationToken);
    }


    #endregion

    #region TrySetRouteEnabled

    /// <summary>
    /// Enable or disable a route. Disabled routes are retained in the working set
    /// but excluded from the YARP snapshot so no traffic is forwarded.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="enabled">Whether to enable route config manager.</param>
    /// <param name="createdBy">The created by used for route config manager.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task<RouteOperationResult> TrySetRouteEnabled(
        string routeId, bool enabled, string? createdBy = "dashboard-user", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(routeId))
        {
            return new RouteOperationResult(false, "Route ID cannot be empty");
        }

        return await ExecuteWithLockAsync("SetRouteEnabled", routeId, config =>
        {
            var dynRoute = config.Routes.FirstOrDefault(r =>
                string.Equals(r.Config.RouteId, routeId, StringComparison.OrdinalIgnoreCase));
            if (dynRoute == null)
            {
                AuditLog.RecordFailure("SetRouteEnabled", routeId, $"Route '{routeId}' not found");
                return Task.FromResult(new RouteOperationResult(false, $"Route '{routeId}' not found"));
            }

            if (dynRoute.Enabled == enabled)
            {
                return Task.FromResult(new RouteOperationResult(true,
                    $"Route '{routeId}' is already {(enabled ? "enabled" : "disabled")}"));
            }

            dynRoute.Enabled = enabled;

            AuditLog.RecordSuccess("SetRouteEnabled", routeId, createdBy, null,
                new { enabled, matchPath = dynRoute.Config.Match?.Path });
            return Task.FromResult(new RouteOperationResult(true,
                $"Route '{routeId}' {(enabled ? "enabled" : "disabled")}"));
        }, cancellationToken);
    }

    #endregion

    #region TryRenameRoute

    /// <summary>
    /// Tries the rename route.
    /// </summary>
    /// <param name="oldRouteId">The old route id.</param>
    /// <param name="newRouteId">The new route id.</param>
    /// <param name="request">The request.</param>
    /// <param name="source">The source.</param>
    /// <param name="createdBy">The created by.</param>
    /// <param name="cancellationToken">Cancels work before persistence starts.</param>
    /// <returns>A Task.</returns>
    public async Task<RouteOperationResult> TryRenameRoute(
        string oldRouteId,
        string newRouteId,
        RegisterRouteRequest request,
        string source = "dashboard",
        string? createdBy = "dashboard-user", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(oldRouteId) || string.IsNullOrWhiteSpace(newRouteId))
        {
            AuditLog.RecordFailure("RenameRoute", oldRouteId ?? "", "Route ID cannot be empty");
            return new RouteOperationResult(false, "Route ID cannot be empty");
        }

        if (string.Equals(oldRouteId, newRouteId, StringComparison.OrdinalIgnoreCase))
        {
            return new RouteOperationResult(false, "Old and new route IDs are the same");
        }

        return await ExecuteWithLockAsync("UpdateRoute", oldRouteId, config =>
        {
            var dynRoute = config.Routes.FirstOrDefault(r =>
                string.Equals(r.Config.RouteId, oldRouteId, StringComparison.OrdinalIgnoreCase));
            if (dynRoute == null)
            {
                AuditLog.RecordFailure("UpdateRoute", oldRouteId, $"Route '{oldRouteId}' not found");
                return Task.FromResult(new RouteOperationResult(false, $"Route '{oldRouteId}' not found"));
            }

            if (config.Routes.Any(r =>
                string.Equals(r.Config.RouteId, newRouteId, StringComparison.OrdinalIgnoreCase)))
            {
                AuditLog.RecordFailure("UpdateRoute", oldRouteId,
                    $"Target route '{newRouteId}' already exists");
                return Task.FromResult(new RouteOperationResult(false, $"Target route '{newRouteId}' already exists"));
            }

            var oldConfig = dynRoute.Config;
            var newConfig = oldConfig with
            {
                RouteId = newRouteId,
                ClusterId = string.IsNullOrWhiteSpace(request.ClusterName) ? oldConfig.ClusterId : request.ClusterName,
                Match = !string.IsNullOrWhiteSpace(request.MatchPath)
                    ? oldConfig.Match with { Path = request.MatchPath }
                    : oldConfig.Match,
                Order = request.Order ?? oldConfig.Order,
                Transforms = request.Transforms?.Select(t => (IReadOnlyDictionary<string, string>)t).ToList()
                    ?? oldConfig.Transforms
            };

            var renamedDynRoute = new DynamicRouteConfig
            {
                Config = newConfig,
                RouteUid = dynRoute.RouteUid,
                ClusterUid = DynamicConfigState.ResolveClusterUid(config, newConfig.ClusterId),
                Enabled = dynRoute.Enabled,
                DisplayName = dynRoute.DisplayName,
                Source = source,
                CreatedAt = dynRoute.CreatedAt,
                CreatedBy = createdBy
            };
            config.Routes.RemoveAll(r =>
                string.Equals(r.Config.RouteId, oldRouteId, StringComparison.OrdinalIgnoreCase));
            config.Routes.Add(renamedDynRoute);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "Route '{OldRouteId}' renamed to '{NewRouteId}'",
                    oldRouteId, newRouteId);
            }
            AuditLog.RecordSuccess("UpdateRoute", $"{oldRouteId} → {newRouteId}", createdBy, null,
                new { oldRouteId, action = "rename" },
                new { newRouteId, clusterId = request.ClusterName, matchPath = request.MatchPath, action = "rename" });
            return Task.FromResult(new RouteOperationResult(true,
                $"Route '{oldRouteId}' renamed to '{newRouteId}'"));
        }, cancellationToken);
    }

    #endregion

    #region Query methods

    /// <summary>
    /// Gets the routes.
    /// </summary>
    /// <returns>A list of RouteConfigs.</returns>
    public IReadOnlyList<RouteConfig> GetRoutes()
    {
        // Direct read from volatile snapshot — no lock needed.
        return State.Config.Routes?.Select(r => r.Config).ToList() ?? [];
    }

    /// <summary>
    /// Gets the dynamic config.
    /// </summary>
    /// <returns>A GatewayDynamicConfig.</returns>
    public GatewayDynamicConfig GetDynamicConfig() => DynamicConfigState.Clone(State.Config);

    #endregion
}

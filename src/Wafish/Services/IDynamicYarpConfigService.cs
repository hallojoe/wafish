using Wafish.Models;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Interface for dynamic YARP configuration management at runtime.
/// Provides thread-safe operations for routes, clusters, health check, heartbeat, and metadata.
/// </summary>
public interface IDynamicYarpConfigService
{
    /// <summary>
    /// Add or update a route (creates or replaces cluster). Thread-safe.
    /// </summary>
    /// <param name="request">The request used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The optional created by for this operation.</param>
    Task<RouteOperationResult> TryAddRoute(RegisterRouteRequest request, string source = "dynamic", string? createdBy = null);

    /// <summary>
    /// Attempts to add route and reports whether it succeeds.
    /// </summary>
    /// <param name="request">The request used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddRoute(RegisterRouteRequest request, string source, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Add or update a route from a complete native YARP <see cref="RouteConfig"/>, preserving all
    /// advanced properties (full Match criteria, Auth/Cors/RateLimiter/Timeout policies, etc.).
    /// </summary>
    /// <param name="route">The YARP route configuration used for this operation.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<RouteOperationResult> TryAddRouteConfig(RouteConfig route, string source = "dashboard", string? createdBy = "dashboard-user");

    /// <summary>
    /// Attempts to add route config and reports whether it succeeds.
    /// </summary>
    /// <param name="route">The YARP route configuration used for this operation.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddRouteConfig(RouteConfig route, string source, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Add or update a cluster from a complete native YARP <see cref="ClusterConfig"/>, preserving all
    /// advanced properties (SessionAffinity, HttpClient, HttpRequest, per-destination metadata, etc.).
    /// </summary>
    /// <param name="cluster">The YARP cluster configuration used for this operation.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<RouteOperationResult> TryAddClusterConfig(ClusterConfig cluster, string source = "dashboard", string? createdBy = "dashboard-user");

    /// <summary>
    /// Attempts to add cluster config and reports whether it succeeds.
    /// </summary>
    /// <param name="cluster">The YARP cluster configuration used for this operation.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddClusterConfig(ClusterConfig cluster, string source, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Remove a route and optionally its orphaned cluster.
    /// </summary>
    /// <param name="routeName">The route name used for dynamic YARP config.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    /// <param name="removeOrphanedCluster">The remove orphaned cluster used for dynamic YARP config.</param>
    Task<RouteOperationResult> TryRemoveRoute(string routeName, string? clientIp = null, bool removeOrphanedCluster = true);

    /// <summary>
    /// Attempts to remove route and reports whether it succeeds.
    /// </summary>
    /// <param name="routeName">The route name used for dynamic YARP config.</param>
    /// <param name="clientIp">The client IP used for dynamic YARP config.</param>
    /// <param name="removeOrphanedCluster">The remove orphaned cluster used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryRemoveRoute(string routeName, string? clientIp, bool removeOrphanedCluster, CancellationToken cancellationToken);

    /// <summary>
    /// Add or update a cluster with destinations.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinations">The destinations used for dynamic YARP config.</param>
    /// <param name="loadBalancingPolicy">The optional load balancing policy for this operation.</param>
    /// <param name="healthCheck">The optional health check for this operation.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The optional created by for this operation.</param>
    /// <param name="metadata">The optional metadata for this operation.</param>
    Task<RouteOperationResult> TryAddCluster(string clusterId, Dictionary<string, string> destinations,
        string? loadBalancingPolicy = null, Models.HealthCheckConfig? healthCheck = null,
        string source = "dynamic", string? createdBy = null,
        Dictionary<string, string>? metadata = null);

    /// <summary>
    /// Attempts to add cluster and reports whether it succeeds.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinations">The destinations used for dynamic YARP config.</param>
    /// <param name="loadBalancingPolicy">The load balancing policy used for dynamic YARP config.</param>
    /// <param name="healthCheck">The health check used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="metadata">The metadata used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddCluster(string clusterId, Dictionary<string, string> destinations,
        string? loadBalancingPolicy, Models.HealthCheckConfig? healthCheck,
        string source, string? createdBy,
        Dictionary<string, string>? metadata, CancellationToken cancellationToken);

    /// <summary>
    /// Add a new cluster from a creation request.
    /// </summary>
    /// <param name="request">The request used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The optional created by for this operation.</param>
    Task<RouteOperationResult> TryAddCluster(CreateClusterRequest request, string source = "dynamic", string? createdBy = null);

    /// <summary>
    /// Attempts to add cluster and reports whether it succeeds.
    /// </summary>
    /// <param name="request">The request used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddCluster(CreateClusterRequest request, string source, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Partially update an existing cluster.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="request">The request used for dynamic YARP config.</param>
    Task<RouteOperationResult> TryUpdateCluster(string clusterId, UpdateClusterRequest request);

    /// <summary>
    /// Attempts to update cluster and reports whether it succeeds.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="request">The request used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryUpdateCluster(string clusterId, UpdateClusterRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Remove a cluster if no routes reference it.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    Task<RouteOperationResult> TryRemoveCluster(string clusterId);

    /// <summary>
    /// Attempts to remove cluster and reports whether it succeeds.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryRemoveCluster(string clusterId, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically rename a cluster and update all referencing routes.
    /// </summary>
    /// <param name="oldClusterId">The old cluster ID used for dynamic YARP config.</param>
    /// <param name="newClusterId">The new cluster ID used for dynamic YARP config.</param>
    /// <param name="destinations">The destinations used for dynamic YARP config.</param>
    /// <param name="loadBalancingPolicy">The optional load balancing policy for this operation.</param>
    /// <param name="healthCheck">The optional health check for this operation.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<RouteOperationResult> TryRenameCluster(string oldClusterId, string newClusterId,
        Dictionary<string, string> destinations, string? loadBalancingPolicy = null,
        Models.HealthCheckConfig? healthCheck = null, string source = "dashboard", string? createdBy = "dashboard-user");

    /// <summary>
    /// Attempts to rename cluster and reports whether it succeeds.
    /// </summary>
    /// <param name="oldClusterId">The old cluster ID used for dynamic YARP config.</param>
    /// <param name="newClusterId">The new cluster ID used for dynamic YARP config.</param>
    /// <param name="destinations">The destinations used for dynamic YARP config.</param>
    /// <param name="loadBalancingPolicy">The load balancing policy used for dynamic YARP config.</param>
    /// <param name="healthCheck">The health check used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryRenameCluster(string oldClusterId, string newClusterId,
        Dictionary<string, string> destinations, string? loadBalancingPolicy,
        Models.HealthCheckConfig? healthCheck, string source, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Get all current routes.
    /// </summary>
    IReadOnlyList<RouteConfig> GetRoutes();

    /// <summary>
    /// Get all current clusters.
    /// </summary>
    IReadOnlyList<ClusterConfig> GetClusters();

    /// <summary>
    /// Get a specific cluster by ID.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    ClusterConfig? GetCluster(string clusterId);

    /// <summary>
    /// Get dynamic configuration metadata.
    /// </summary>
    GatewayDynamicConfig? GetDynamicConfig();

    /// <summary>
    /// Re-apply dynamic config to YARP in-memory provider.
    /// </summary>
    void RefreshConfig();

    /// <summary>
    /// Refreshes config from its source.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task RefreshConfigAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Save dynamic configuration to persistence.
    /// </summary>
    Task SaveDynamicConfig();

    /// <summary>
    /// Saves dynamic config for later use.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task SaveDynamicConfig(CancellationToken cancellationToken);

    /// <summary>
    /// Replace entire configuration in one batch operation (used for rollback).
    /// </summary>
    /// <param name="newRoutes">The new routes used for dynamic YARP config.</param>
    /// <param name="newClusters">The new clusters used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="routeActivation">The optional route activation for this operation.</param>
    Task ReplaceAllConfig(IReadOnlyList<RouteConfig> newRoutes, IReadOnlyList<ClusterConfig> newClusters,
        string source = "rollback", string? createdBy = "dashboard-user", IReadOnlyDictionary<string, bool>? routeActivation = null);

    /// <summary>
    /// Replaces the current all config with the supplied data.
    /// </summary>
    /// <param name="newRoutes">The new routes used for dynamic YARP config.</param>
    /// <param name="newClusters">The new clusters used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="routeActivation">The route activation used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task ReplaceAllConfig(IReadOnlyList<RouteConfig> newRoutes, IReadOnlyList<ClusterConfig> newClusters,
        string source, string? createdBy, IReadOnlyDictionary<string, bool>? routeActivation, CancellationToken cancellationToken);

    /// <summary>
    /// Batch add-or-update clusters and routes in a single lock/persist/publish cycle.
    /// Used by config import so N items cost one full save + one publish instead of N.
    /// </summary>
    /// <param name="clusters">The clusters used for dynamic YARP config.</param>
    /// <param name="routes">The routes used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="routeActivation">The optional route activation for this operation.</param>
    Task<RouteOperationResult> ImportBatchAsync(
        IReadOnlyList<ClusterConfig> clusters, IReadOnlyList<RouteConfig> routes,
        string source = "import", string? createdBy = "dashboard-user", IReadOnlyDictionary<string, bool>? routeActivation = null);

    /// <summary>
    /// Loads batch into the current configuration.
    /// </summary>
    /// <param name="clusters">The clusters used for dynamic YARP config.</param>
    /// <param name="routes">The routes used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="routeActivation">The route activation used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> ImportBatchAsync(
        IReadOnlyList<ClusterConfig> clusters, IReadOnlyList<RouteConfig> routes,
        string source, string? createdBy, IReadOnlyDictionary<string, bool>? routeActivation, CancellationToken cancellationToken);

    /// <summary>
    /// Update heartbeat timestamp for a registered service.
    /// </summary>
    /// <param name="routeName">The route name used for dynamic YARP config.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    bool UpdateHeartbeat(string routeName, string? clientIp = null);

    /// <summary>
    /// Atomically rename a route (repoint references + delete old).
    /// </summary>
    /// <param name="oldRouteId">The old route ID used for dynamic YARP config.</param>
    /// <param name="newRouteId">The new route ID used for dynamic YARP config.</param>
    /// <param name="request">The request used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<RouteOperationResult> TryRenameRoute(string oldRouteId, string newRouteId, RegisterRouteRequest request,
        string source = "dashboard", string? createdBy = "dashboard-user");

    /// <summary>
    /// Attempts to rename route and reports whether it succeeds.
    /// </summary>
    /// <param name="oldRouteId">The old route ID used for dynamic YARP config.</param>
    /// <param name="newRouteId">The new route ID used for dynamic YARP config.</param>
    /// <param name="request">The request used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryRenameRoute(string oldRouteId, string newRouteId, RegisterRouteRequest request,
        string source, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Enable or disable a route. Disabled routes are retained but excluded from forwarding.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="enabled">Whether to enable dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<RouteOperationResult> TrySetRouteEnabled(string routeId, bool enabled, string? createdBy = "dashboard-user");

    /// <summary>
    /// Attempts to set route enabled and reports whether it succeeds.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="enabled">Whether to enable dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TrySetRouteEnabled(string routeId, bool enabled, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically delete multiple clusters under a single lock/persist/publish cycle.
    /// Clusters referenced by any route are refused (per-item failure) and left intact.
    /// </summary>
    /// <param name="clusterIds">The cluster IDs used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<BatchOperationResult> BatchDeleteClustersAsync(
        IReadOnlyList<string> clusterIds, string? createdBy = "dashboard-user");

    /// <summary>
    /// Removes the requested clusters in one batch.
    /// </summary>
    /// <param name="clusterIds">The cluster IDs used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<BatchOperationResult> BatchDeleteClustersAsync(
        IReadOnlyList<string> clusterIds, string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically delete multiple routes under a single lock/persist/publish cycle.
    /// Optionally removes clusters left orphaned by the deletion.
    /// </summary>
    /// <param name="routeIds">The route IDs used for dynamic YARP config.</param>
    /// <param name="removeOrphanedClusters">The remove orphaned clusters used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<BatchOperationResult> BatchDeleteRoutesAsync(
        IReadOnlyList<string> routeIds, bool removeOrphanedClusters = false,
        string? createdBy = "dashboard-user");

    /// <summary>
    /// Removes the requested routes in one batch.
    /// </summary>
    /// <param name="routeIds">The route IDs used for dynamic YARP config.</param>
    /// <param name="removeOrphanedClusters">The remove orphaned clusters used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<BatchOperationResult> BatchDeleteRoutesAsync(
        IReadOnlyList<string> routeIds, bool removeOrphanedClusters,
        string? createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically enable or disable multiple routes under a single lock/persist/publish cycle.
    /// </summary>
    /// <param name="routeIds">The route IDs used for dynamic YARP config.</param>
    /// <param name="enabled">Whether to enable dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    Task<BatchOperationResult> BatchSetRoutesEnabledAsync(
        IReadOnlyList<string> routeIds, bool enabled, string? createdBy = "dashboard-user");

    /// <summary>
    /// Applies the requested routes enabled changes in one batch.
    /// </summary>
    /// <param name="routeIds">The route IDs used for dynamic YARP config.</param>
    /// <param name="enabled">Whether to enable dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<BatchOperationResult> BatchSetRoutesEnabledAsync(
        IReadOnlyList<string> routeIds, bool enabled, string? createdBy, CancellationToken cancellationToken);
}

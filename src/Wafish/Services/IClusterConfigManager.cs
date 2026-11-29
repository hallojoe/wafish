using Wafish.Models;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Cluster CRUD operations on the dynamic config working set. All methods are thread-safe
/// via an externally-injected <see cref="System.Threading.SemaphoreSlim"/> shared with
/// the route config manager.
/// </summary>
internal interface IClusterConfigManager
{
    /// <summary>
    /// Add or update a cluster from a complete native <see cref="ClusterConfig"/>.
    /// </summary>
    /// <param name="cluster">The YARP cluster configuration used for this operation.</param>
    /// <param name="source">The source used for cluster config manager.</param>
    /// <param name="createdBy">The created by used for cluster config manager.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddClusterConfig(ClusterConfig cluster, string source, string? createdBy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Add or update a cluster with destinations dictionary.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinations">The destinations used for cluster config manager.</param>
    /// <param name="loadBalancingPolicy">The load balancing policy used for cluster config manager.</param>
    /// <param name="healthCheck">The health check used for cluster config manager.</param>
    /// <param name="source">The source used for cluster config manager.</param>
    /// <param name="createdBy">The created by used for cluster config manager.</param>
    /// <param name="metadata">The optional metadata for this operation.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddCluster(string clusterId, Dictionary<string, string> destinations,
        string? loadBalancingPolicy, Models.HealthCheckConfig? healthCheck, string source, string? createdBy,
        Dictionary<string, string>? metadata = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Add a new cluster from a creation request.
    /// </summary>
    /// <param name="request">The request used for cluster config manager.</param>
    /// <param name="source">The source used for cluster config manager.</param>
    /// <param name="createdBy">The created by used for cluster config manager.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryAddCluster(CreateClusterRequest request, string source, string? createdBy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Partially update an existing cluster.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="request">The request used for cluster config manager.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryUpdateCluster(string clusterId, UpdateClusterRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Remove a cluster if no routes reference it.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryRemoveCluster(string clusterId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically rename a cluster and update all referencing routes.
    /// </summary>
    /// <param name="oldClusterId">The old cluster ID used for cluster config manager.</param>
    /// <param name="newClusterId">The new cluster ID used for cluster config manager.</param>
    /// <param name="destinations">The destinations used for cluster config manager.</param>
    /// <param name="loadBalancingPolicy">The load balancing policy used for cluster config manager.</param>
    /// <param name="healthCheck">The health check used for cluster config manager.</param>
    /// <param name="source">The source used for cluster config manager.</param>
    /// <param name="createdBy">The created by used for cluster config manager.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<RouteOperationResult> TryRenameCluster(string oldClusterId, string newClusterId,
        Dictionary<string, string> destinations, string? loadBalancingPolicy,
        Models.HealthCheckConfig? healthCheck, string source, string? createdBy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get all current clusters from the proxy provider.
    /// </summary>
    IReadOnlyList<ClusterConfig> GetClusters();

    /// <summary>
    /// Get a specific cluster by ID.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    ClusterConfig? GetCluster(string clusterId);
}

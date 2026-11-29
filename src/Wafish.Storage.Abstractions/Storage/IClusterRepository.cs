namespace Wafish.Storage;

/// <summary>
/// Cluster repository for YARP cluster and destination entity CRUD operations.
/// </summary>
public interface IClusterRepository
{
    /// <summary>
    /// Returns cluster for the current operation.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<ClusterEntity?> GetClusterAsync(string clusterId, CancellationToken ct = default);

    /// <summary>
    /// Returns all clusters for the current operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<ClusterEntity>> GetAllClustersAsync(CancellationToken ct = default);

    /// <summary>
    /// Saves cluster for later use.
    /// </summary>
    /// <param name="cluster">The cluster to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveClusterAsync(ClusterEntity cluster, CancellationToken ct = default);

    /// <summary>
    /// Saves clusters for later use.
    /// </summary>
    /// <param name="clusters">The clusters to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveClustersAsync(IEnumerable<ClusterEntity> clusters, CancellationToken ct = default);

    /// <summary>
    /// Removes cluster from the current data.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteClusterAsync(string clusterId, CancellationToken ct = default);

    // Destinations (belong to cluster)
    /// <summary>
    /// Returns destinations for the current operation.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<DestinationEntity>> GetDestinationsAsync(string clusterId, CancellationToken ct = default);

    /// <summary>
    /// Saves destinations for later use.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinations">The destinations to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveDestinationsAsync(string clusterId, IEnumerable<DestinationEntity> destinations, CancellationToken ct = default);

    /// <summary>
    /// Removes destinations from the current data.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteDestinationsAsync(string clusterId, CancellationToken ct = default);
}

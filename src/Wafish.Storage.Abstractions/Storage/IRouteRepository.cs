namespace Wafish.Storage;

/// <summary>
/// Route repository for YARP route entity CRUD operations.
/// </summary>
public interface IRouteRepository
{
    /// <summary>
    /// Returns route for the current operation.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<RouteEntity?> GetRouteAsync(string routeId, CancellationToken ct = default);

    /// <summary>
    /// Returns all routes for the current operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<RouteEntity>> GetAllRoutesAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns routes by cluster for the current operation.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<RouteEntity>> GetRoutesByClusterAsync(string clusterId, CancellationToken ct = default);

    /// <summary>
    /// Saves route for later use.
    /// </summary>
    /// <param name="route">The route to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveRouteAsync(RouteEntity route, CancellationToken ct = default);

    /// <summary>
    /// Saves routes for later use.
    /// </summary>
    /// <param name="routes">The routes to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveRoutesAsync(IEnumerable<RouteEntity> routes, CancellationToken ct = default);

    /// <summary>
    /// Removes route from the current data.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteRouteAsync(string routeId, CancellationToken ct = default);

    /// <summary>
    /// Removes routes by cluster from the current data.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteRoutesByClusterAsync(string clusterId, CancellationToken ct = default);
}

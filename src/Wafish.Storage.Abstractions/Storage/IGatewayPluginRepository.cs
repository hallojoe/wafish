namespace Wafish.Storage;

/// <summary>
/// Persists installed gateway plugin state independently from route/cluster bindings.
/// </summary>
public interface IGatewayPluginRepository
{
    /// <summary>
    /// Returns all for the current operation.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<IReadOnlyList<GatewayPluginEntity>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns gateway plugin for the current operation.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<GatewayPluginEntity?> GetAsync(string pluginId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts or updates gateway plugin using the supplied values.
    /// </summary>
    /// <param name="plugin">The plugin to persist.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task UpsertAsync(GatewayPluginEntity plugin, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes gateway plugin from the current data.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task DeleteAsync(string pluginId, CancellationToken cancellationToken = default);
}

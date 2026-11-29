using System.Threading;
using System.Threading.Tasks;
using Wafish.Storage.Abstractions.Storage.Entities;

namespace Wafish.Storage;

/// <summary>
/// Persists plugin runtime state (circuit breaker, rate-limit stats, WAF counts, etc.)
/// separately from configuration data.
/// </summary>
public interface IPluginRuntimeStateRepository
{
    /// <summary>
    /// Get a specific runtime state entry.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="targetType">The target type used for plugin runtime state.</param>
    /// <param name="targetUid">The target UID used for plugin runtime state.</param>
    /// <param name="nodeId">The node ID used for plugin runtime state.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<PluginRuntimeStateEntity?> GetAsync(
        string pluginId, string targetType, string targetUid, string nodeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get all runtime state entries for a plugin.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<IReadOnlyList<PluginRuntimeStateEntity>> GetAllByPluginAsync(
        string pluginId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get all runtime state entries for a plugin and target.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="targetType">The target type used for plugin runtime state.</param>
    /// <param name="targetUid">The target UID used for plugin runtime state.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<IReadOnlyList<PluginRuntimeStateEntity>> GetByTargetAsync(
        string pluginId, string targetType, string targetUid,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert or update a runtime state entry (upsert by composite key).
    /// </summary>
    /// <param name="entity">The entity to persist.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task UpsertAsync(PluginRuntimeStateEntity entity, CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete a specific runtime state entry.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="targetType">The target type used for plugin runtime state.</param>
    /// <param name="targetUid">The target UID used for plugin runtime state.</param>
    /// <param name="nodeId">The node ID used for plugin runtime state.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<bool> DeleteAsync(
        string pluginId, string targetType, string targetUid, string nodeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete all runtime state entries for a plugin.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<int> DeleteAllByPluginAsync(string pluginId, CancellationToken cancellationToken = default);
}

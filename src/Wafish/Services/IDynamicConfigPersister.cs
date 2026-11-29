using Wafish.Models;

namespace Wafish.Services;

/// <summary>
/// Persistence layer for <see cref="GatewayDynamicConfig"/> — loads from and saves to
/// <see cref="Storage.IConfigurationSnapshotRepository"/>.
/// </summary>
internal interface IDynamicConfigPersister
{
    /// <summary>
    /// Load the full dynamic config from repository.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<GatewayDynamicConfig> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Persist the entire config to repository. Deletes stale DB rows not present in the
    /// in-memory set, then upserts routes/clusters/destinations from the config.
    /// </summary>
    /// <param name="config">The route and cluster state used for this configuration operation.</param>
    /// <param name="operationName">The operation name to persist.</param>
    /// <param name="targetName">The target name to persist.</param>
    Task SaveAsync(GatewayDynamicConfig config, string operationName, string? targetName = null);
}

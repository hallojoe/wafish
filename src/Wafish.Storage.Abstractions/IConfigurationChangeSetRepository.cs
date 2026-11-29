using Wafish.Storage.Entities;

namespace Wafish.Storage;

/// <summary>
/// Optional atomic replacement of configuration, bindings, and an idempotency receipt.
/// </summary>
public interface IConfigurationChangeSetRepository : IIdempotentConfigurationSnapshotRepository
{
    /// <summary>
    /// Checks both revisions before any write. Returns the committed binding revision.
    /// </summary>
    /// <param name="snapshot">The snapshot to persist.</param>
    /// <param name="expectedVersion">The revision the caller expects before applying the update.</param>
    /// <param name="expectedBindingRevision">The expected binding revision to persist.</param>
    /// <param name="bindings">The bindings to persist.</param>
    /// <param name="key">The key to persist.</param>
    /// <param name="fingerprint">The fingerprint to persist.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task<long> SaveChangeSetAsync(ConfigurationSnapshot snapshot, long expectedVersion, long expectedBindingRevision,
        IReadOnlyList<PluginBindingEntity> bindings, string key, string fingerprint, CancellationToken cancellationToken = default);
}

namespace Wafish.Storage;

/// <summary>
/// Optional atomic configuration receipts. Keys remain reserved for at least 24 hours after commit.
/// </summary>
public interface IIdempotentConfigurationSnapshotRepository : IConfigurationSnapshotRepository
{
    /// <summary>
    /// Returns receipt for the current operation.
    /// </summary>
    /// <param name="key">The key used for idempotent configuration snapshot.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<ConfigurationMutationReceipt?> GetReceiptAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves with receipt for later use.
    /// </summary>
    /// <param name="snapshot">The snapshot to persist.</param>
    /// <param name="expectedVersion">The revision the caller expects before applying the update.</param>
    /// <param name="key">The key to persist.</param>
    /// <param name="fingerprint">The fingerprint to persist.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    Task SaveWithReceiptAsync(ConfigurationSnapshot snapshot, long expectedVersion, string key, string fingerprint, CancellationToken cancellationToken = default);

    /// <summary>
    /// Handles complete receipt.
    /// </summary>
    /// <param name="key">The key used for idempotent configuration snapshot.</param>
    /// <param name="resultJson">The result JSON used for idempotent configuration snapshot.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task CompleteReceiptAsync(string key, string resultJson, CancellationToken cancellationToken = default);
}

/// <summary>
/// A committed request fingerprint and its original result. Null ResultJson means activation acknowledgement is unresolved.
/// </summary>
/// <param name="Key">The key included in this configuration mutation receipt.</param>
/// <param name="Fingerprint">The fingerprint included in this configuration mutation receipt.</param>
/// <param name="Version">The revision to read, validate, or assign.</param>
/// <param name="ResultJson">The result JSON included in this configuration mutation receipt.</param>
public sealed record ConfigurationMutationReceipt(string Key, string Fingerprint, long Version, string? ResultJson);

/// <summary>
/// Signals a configuration receipt exists failure to the caller.
/// </summary>
/// <param name="key">The key included in this configuration receipt exists exception.</param>
public sealed class ConfigurationReceiptExistsException(string key) : Exception("A configuration receipt already exists for this key.")
{
    public string Key { get; } = key;
}

namespace Wafish.Storage;

/// <summary>
/// Repository interface for log settings key-value storage.
/// Uses the proxy_log_settings table in SQLite.
/// </summary>
public interface ILogSettingsRepository
{
    /// <summary>
    /// Load all settings as key-value pairs from proxy_log_settings.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<Dictionary<string, string>> LoadAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Save (upsert) a key-value pair into proxy_log_settings.
    /// </summary>
    /// <param name="key">The key to persist.</param>
    /// <param name="value">The value to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveAsync(string key, string value, CancellationToken ct = default);

    /// <summary>
    /// Save multiple key-value pairs in a single transaction.
    /// </summary>
    /// <param name="pairs">The pairs to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveBatchAsync(IEnumerable<(string Key, string Value)> pairs, CancellationToken ct = default);

    /// <summary>
    /// Delete all rows from proxy_log_settings.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    Task ClearAsync(CancellationToken ct = default);
}

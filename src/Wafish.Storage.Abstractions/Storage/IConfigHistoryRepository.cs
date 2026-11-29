namespace Wafish.Storage;

/// <summary>
/// Config history repository for configuration version management.
/// </summary>
public interface IConfigHistoryRepository
{
    /// <summary>
    /// Returns config history for the current operation.
    /// </summary>
    /// <param name="versionId">The version ID used for config history.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<ConfigHistoryEntity?> GetConfigHistoryAsync(string versionId, CancellationToken ct = default);
    /// <summary>
    /// Return 1–500 rows, ordered by creation time descending, then version ID descending.
    /// </summary>
    /// <param name="limit">The maximum value the operation allows.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<ConfigHistoryEntity>> GetConfigHistoryListAsync(int limit = 50, CancellationToken ct = default);

    /// <summary>
    /// Saves config history for later use.
    /// </summary>
    /// <param name="history">The history to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveConfigHistoryAsync(ConfigHistoryEntity history, CancellationToken ct = default);

    /// <summary>
    /// Removes config history from the current data.
    /// </summary>
    /// <param name="versionId">The version ID used for config history.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteConfigHistoryAsync(string versionId, CancellationToken ct = default);

    /// <summary>
    /// Removes old config history from the current data.
    /// </summary>
    /// <param name="keepCount">The keep count used for config history.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteOldConfigHistoryAsync(int keepCount, CancellationToken ct = default);

    /// <summary>
    /// Clears the current config history state.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    Task ClearConfigHistoryAsync(CancellationToken ct = default);
}

namespace Wafish.Storage;

/// <summary>
/// Audit log repository for config change audit persistence.
/// </summary>
public interface IAuditLogRepository
{
    /// <summary>
    /// Return 1–500 rows, ordered by timestamp descending, then audit ID descending.
    /// </summary>
    /// <param name="limit">The maximum value the operation allows.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<AuditLogEntity>> GetAuditLogsAsync(int limit = 200, CancellationToken ct = default);
    /// <summary>
    /// Use the same bounds and stable ordering as GetAuditLogsAsync for one target.
    /// </summary>
    /// <param name="target">The target used for audit log.</param>
    /// <param name="limit">The maximum value the operation allows.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<AuditLogEntity>> GetAuditLogsByTargetAsync(string target, int limit = 50, CancellationToken ct = default);

    /// <summary>
    /// Saves audit log for later use.
    /// </summary>
    /// <param name="audit">The audit to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveAuditLogAsync(AuditLogEntity audit, CancellationToken ct = default);

    /// <summary>
    /// Removes old audit logs from the current data.
    /// </summary>
    /// <param name="keepCount">The keep count used for audit log.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task DeleteOldAuditLogsAsync(int keepCount, CancellationToken ct = default);
}

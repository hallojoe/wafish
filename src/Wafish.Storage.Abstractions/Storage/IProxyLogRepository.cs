using Wafish.Storage.Entities;

namespace Wafish.Storage;

/// <summary>
/// Repository interface for proxy log persistence and query operations.
/// Handles both write (batch insert) and read (history, detail, stats) operations
/// against the proxy_logs_meta and proxy_logs_body SQLite tables.
/// </summary>
public interface IProxyLogRepository
{
    /// <summary>
    /// Batch insert log entries into proxy_logs_meta and proxy_logs_body tables.
    /// Each LogEntry is split: lightweight fields go to meta, large fields go to body.
    /// Uses a single transaction for the entire batch.
    /// </summary>
    /// <param name="metaEntries">The meta entries used for proxy log.</param>
    /// <param name="bodyEntries">The body entries used for proxy log.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task WriteBatchAsync(IReadOnlyList<ProxyLogMetaEntity> metaEntries, IReadOnlyList<ProxyLogBodyEntity?> bodyEntries, CancellationToken ct = default);

    /// <summary>
    /// Get a single log detail (full body fields) by meta ID.
    /// Returns null if the meta ID doesn't exist or has no body row.
    /// </summary>
    /// <param name="metaId">The meta ID used for proxy log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<ProxyLogBodyEntity?> GetBodyByMetaIdAsync(long metaId, CancellationToken ct = default);

    /// <summary>
    /// Get a single log meta row by ID.
    /// </summary>
    /// <param name="metaId">The meta ID used for proxy log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<ProxyLogMetaEntity?> GetMetaByIdAsync(long metaId, CancellationToken ct = default);

    /// <summary>
    /// Query historical log metadata with pagination and filtering.
    /// Only reads metadata. Page numbers below one use page one; page sizes clamp to 1–500.
    /// Sort by timestamp descending, then numeric ID descending. Count and rows share one read snapshot.
    /// Stable datasets have no skipped or duplicate rows across pages. Concurrent writes can shift later pages.
    /// String filters above 1,024 characters throw ArgumentException. Offsets use 64-bit arithmetic.
    /// </summary>
    /// <param name="page">The page used for proxy log.</param>
    /// <param name="pageSize">The page size used for proxy log.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="level">The optional level for this operation.</param>
    /// <param name="statusCodeMin">The optional status code min for this operation.</param>
    /// <param name="statusCodeMax">The optional status code max for this operation.</param>
    /// <param name="startTime">The optional start time for this operation.</param>
    /// <param name="endTime">The optional end time for this operation.</param>
    /// <param name="keyword">The optional keyword for this operation.</param>
    /// <param name="eventType">The optional event type for this operation.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task<(List<ProxyLogMetaEntity> Items, int TotalCount)> SearchAsync(
        int page, int pageSize,
        string? routeId = null, string? clusterId = null, string? level = null,
        int? statusCodeMin = null, int? statusCodeMax = null,
        DateTime? startTime = null, DateTime? endTime = null,
        string? keyword = null, string? eventType = null,
        CancellationToken ct = default);

    /// <summary>
    /// Delete expired log metadata (and cascade-delete associated body rows).
    /// meta retention: entries older than metaRetentionDays are deleted.
    /// body retention: body rows older than bodyRetentionDays are deleted (even if meta still exists).
    /// </summary>
    /// <param name="metaRetentionDays">The meta retention days used for proxy log.</param>
    /// <param name="bodyRetentionDays">The body retention days used for proxy log.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task CleanupAsync(int metaRetentionDays, int bodyRetentionDays, CancellationToken ct = default);

    /// <summary>
    /// Execute WAL checkpoint (TRUNCATE mode) to keep WAL file size bounded.
    /// Should be called after cleanup operations.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    Task CheckpointAsync(CancellationToken ct = default);

    /// <summary>
    /// Get aggregate statistics from the meta table for the last N minutes.
    /// Used by DashboardApiController.GetStats() instead of scanning the in-memory buffer.
    /// </summary>
    /// <param name="recentMinutes">The recent minutes used for proxy log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<ProxyLogStatsResult> GetStatsAsync(int recentMinutes, CancellationToken ct = default);

    /// <summary>
    /// Get traffic data aggregated by time bucket for operations dashboard.
    /// Returns time-bucketed counts of requests and errors.
    /// </summary>
    /// <param name="startTime">The start time used for proxy log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<List<ProxyLogTrafficBucket>> GetTrafficDataAsync(DateTime startTime, CancellationToken ct = default);

    /// <summary>
    /// Get top error routes ranked by error count for operations dashboard.
    /// </summary>
    /// <param name="startTime">The start time used for proxy log.</param>
    /// <param name="count">The count used for proxy log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<List<ProxyLogRouteIssue>> GetTopIssuesAsync(DateTime startTime, int count, CancellationToken ct = default);

    /// <summary>
    /// Get alert summary: count of 5xx errors in the last N minutes.
    /// </summary>
    /// <param name="minutes">The minutes used for proxy log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<int> GetRecent5xxCountAsync(int minutes, CancellationToken ct = default);
}

/// <summary>
/// Aggregate statistics result from SQLite meta table query.
/// </summary>
public class ProxyLogStatsResult
{
    public long TotalRequests { get; set; }
    public long SuccessCount { get; set; }
    public long ErrorCount { get; set; }
    public double AvgLatencyMs { get; set; }
    public double P50LatencyMs { get; set; }
    public double P90LatencyMs { get; set; }
    public double P99LatencyMs { get; set; }
    public int RequestsPerMinute { get; set; }
}

/// <summary>
/// Time-bucketed traffic data for operations dashboard.
/// </summary>
public class ProxyLogTrafficBucket
{
    public DateTime TimeBucket { get; set; }
    public int RequestCount { get; set; }
    public int ErrorCount { get; set; }
}

/// <summary>
/// Route-level issue summary for operations dashboard.
/// </summary>
public class ProxyLogRouteIssue
{
    public string? RouteId { get; set; }
    public int TotalCount { get; set; }
    public int ErrorCount { get; set; }
}

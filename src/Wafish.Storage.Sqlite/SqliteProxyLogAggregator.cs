using Wafish.Storage;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// Handles statistical aggregation queries on proxy_logs_meta:
/// stats, traffic data, top issues, recent 5xx counts.
/// </summary>
internal sealed class SqliteProxyLogAggregator
{
    private readonly SqliteConnectionFactory _connections;
    private readonly SqliteProxyLogBatchWriter _writer;

    /// <summary>
    /// Creates an instance of <see cref="SqliteProxyLogAggregator"/> with the supplied inputs.
    /// </summary>
    /// <param name="connections">The connections used for SQLite proxy log aggregator.</param>
    /// <param name="writer">The writer used for SQLite proxy log aggregator.</param>
    public SqliteProxyLogAggregator(SqliteConnectionFactory connections, SqliteProxyLogBatchWriter writer)
    {
        _connections = connections;
        _writer = writer;
    }

    /// <summary>
    /// Checks for the presence of column.
    /// </summary>
    /// <param name="name">The name used for SQLite proxy log aggregator.</param>
    private bool HasColumn(string name) => _writer.MetaColumns.Contains(name);

    /// <summary>
    /// Returns stats for the current operation.
    /// </summary>
    /// <param name="recentMinutes">The recent minutes used for SQLite proxy log aggregator.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S2077", Justification = "eventFilter is one of two SQL literals. The time filter is a bound parameter.")]
    public async Task<ProxyLogStatsResult> GetStatsAsync(int recentMinutes, CancellationToken ct)
    {
        if (!HasColumn("StatusCode"))
        {
            return new ProxyLogStatsResult();
        }

        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);

        var fromTime = _connections.Clock.GetUtcNow().UtcDateTime.AddMinutes(-recentMinutes).ToString("O");
        var eventFilter = HasColumn("EventType") ? "AND EventType = 'ProxyResponse'" : "";

        await using var statsCmd = conn.CreateCommand();
        statsCmd.CommandText = $"""
            SELECT
                COUNT(*) as total,
                SUM(CASE WHEN StatusCode BETWEEN 200 AND 399 THEN 1 ELSE 0 END) as success,
                SUM(CASE WHEN StatusCode >= 400 THEN 1 ELSE 0 END) as errors,
                AVG(CASE WHEN ElapsedMs > 0 THEN ElapsedMs ELSE NULL END) as avg_latency,
                COUNT(*) as recent_count
            FROM proxy_logs_meta
            WHERE julianday(Timestamp) >= julianday(@from) {eventFilter}
            """;
        statsCmd.Parameters.AddWithValue("@from", fromTime);
        await using var reader = await statsCmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);

        var result = new ProxyLogStatsResult
        {
            TotalRequests = reader.IsDBNull(0) ? 0 : reader.GetInt64(0),
            SuccessCount = reader.IsDBNull(1) ? 0 : reader.GetInt64(1),
            ErrorCount = reader.IsDBNull(2) ? 0 : reader.GetInt64(2),
            AvgLatencyMs = reader.IsDBNull(3) ? 0 : reader.GetDouble(3)
        };

        var recentMinutesSpan = recentMinutes > 0 ? recentMinutes : 1;
        result.RequestsPerMinute = result.TotalRequests > 0 ? (int)(result.TotalRequests / recentMinutesSpan) : 0;

        if (HasColumn("ElapsedMs") && HasColumn("EventType"))
        {
            result.P50LatencyMs = await GetPercentileAsync(conn, fromTime, 0.50, ct);
            result.P90LatencyMs = await GetPercentileAsync(conn, fromTime, 0.90, ct);
            result.P99LatencyMs = await GetPercentileAsync(conn, fromTime, 0.99, ct);
        }

        return result;
    }

    /// <summary>
    /// Returns traffic data for the current operation.
    /// </summary>
    /// <param name="startTime">The start time used for SQLite proxy log aggregator.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S2077", Justification = "eventFilter is one of two SQL literals. The time filter is a bound parameter.")]
    public async Task<List<ProxyLogTrafficBucket>> GetTrafficDataAsync(DateTime startTime, CancellationToken ct)
    {
        if (!HasColumn("StatusCode"))
        {
            return [];
        }

        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        var eventFilter = HasColumn("EventType") ? "AND EventType = 'ProxyResponse'" : "";
        cmd.CommandText = $"""
            SELECT
                strftime('%Y-%m-%d %H:%M', Timestamp, 'localtime') as time_bucket,
                COUNT(*) as request_count,
                SUM(CASE WHEN StatusCode >= 400 THEN 1 ELSE 0 END) as error_count
            FROM proxy_logs_meta
            WHERE julianday(Timestamp) >= julianday(@from) {eventFilter}
            GROUP BY time_bucket
            ORDER BY time_bucket
            """;
        cmd.Parameters.AddWithValue("@from", StorageTimestamp.Format(startTime));

        var result = new List<ProxyLogTrafficBucket>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            result.Add(new ProxyLogTrafficBucket
            {
                TimeBucket = DateTime.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                RequestCount = reader.GetInt32(1),
                ErrorCount = reader.IsDBNull(2) ? 0 : reader.GetInt32(2)
            });
        }

        return result;
    }

    /// <summary>
    /// Returns top issues for the current operation.
    /// </summary>
    /// <param name="startTime">The start time used for SQLite proxy log aggregator.</param>
    /// <param name="count">The count used for SQLite proxy log aggregator.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S2077", Justification = "eventFilter is one of two SQL literals. Time and limit values are bound parameters.")]
    public async Task<List<ProxyLogRouteIssue>> GetTopIssuesAsync(DateTime startTime, int count, CancellationToken ct)
    {
        if (!HasColumn("StatusCode") || !HasColumn("RouteId"))
        {
            return [];
        }

        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        var eventFilter = HasColumn("EventType") ? "AND EventType = 'ProxyResponse'" : "";
        cmd.CommandText = $"""
            SELECT
                RouteId,
                COUNT(*) as total_count,
                SUM(CASE WHEN StatusCode >= 400 THEN 1 ELSE 0 END) as error_count
            FROM proxy_logs_meta
            WHERE julianday(Timestamp) >= julianday(@from) {eventFilter}
            GROUP BY RouteId
            ORDER BY error_count DESC, RouteId ASC
            LIMIT @lim
            """;
        cmd.Parameters.AddWithValue("@from", StorageTimestamp.Format(startTime));
        cmd.Parameters.AddWithValue("@lim", RepositoryQueryLimits.Limit(count));

        var result = new List<ProxyLogRouteIssue>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            result.Add(new ProxyLogRouteIssue
            {
                RouteId = reader.IsDBNull(0) ? null : reader.GetString(0),
                TotalCount = reader.GetInt32(1),
                ErrorCount = reader.IsDBNull(2) ? 0 : reader.GetInt32(2)
            });
        }

        return result;
    }

    /// <summary>
    /// Returns recent5xx count for the current operation.
    /// </summary>
    /// <param name="minutes">The minutes used for SQLite proxy log aggregator.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S2077", Justification = "eventFilter is one of two SQL literals. The interval is a bound parameter.")]
    public async Task<int> GetRecent5xxCountAsync(int minutes, CancellationToken ct)
    {
        if (!HasColumn("StatusCode"))
        {
            return 0;
        }

        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        var eventFilter = HasColumn("EventType") ? "AND EventType = 'ProxyResponse'" : "";
        cmd.CommandText = $"""
            SELECT COUNT(*) FROM proxy_logs_meta
            WHERE julianday(Timestamp) BETWEEN julianday(@from) AND julianday(@now)
              AND StatusCode >= 500
              {eventFilter}
            """;
        var now = _connections.Clock.GetUtcNow().UtcDateTime;
        cmd.Parameters.AddWithValue("@from", StorageTimestamp.Format(now.AddMinutes(-minutes)));
        cmd.Parameters.AddWithValue("@now", StorageTimestamp.Format(now));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>
    /// Returns percentile for the current operation.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="fromTime">The from time used for SQLite proxy log aggregator.</param>
    /// <param name="percentile">The percentile used for SQLite proxy log aggregator.</param>
    /// <param name="ct">A token that cancels the read.</param>
    private static async Task<double> GetPercentileAsync(SqliteConnection conn, string fromTime, double percentile, CancellationToken ct)
    {
        await using var countCmd = conn.CreateCommand();
        countCmd.CommandText = """
            SELECT COUNT(*) FROM proxy_logs_meta
            WHERE julianday(Timestamp) >= julianday(@from) AND EventType = 'ProxyResponse' AND ElapsedMs > 0
            """;
        countCmd.Parameters.AddWithValue("@from", fromTime);
        var total = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct));
        if (total == 0)
        {
            return 0;
        }

        var offset = (int)(total * percentile);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ElapsedMs FROM proxy_logs_meta
            WHERE julianday(Timestamp) >= julianday(@from) AND EventType = 'ProxyResponse' AND ElapsedMs > 0
            ORDER BY ElapsedMs
            LIMIT 1 OFFSET @off
            """;
        cmd.Parameters.AddWithValue("@from", fromTime);
        cmd.Parameters.AddWithValue("@off", offset);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is DBNull or null ? 0 : Convert.ToDouble(result);
    }
}

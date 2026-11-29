using Wafish.Storage.Entities;
using Wafish.Storage;
using Microsoft.Data.Sqlite;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// Handles paginated queries and detail retrieval from proxy_logs_meta and proxy_logs_body.
/// </summary>
internal sealed class SqliteProxyLogReader
{
    private readonly SqliteConnectionFactory _connections;
    private readonly SqliteProxyLogBatchWriter _writer; // for MetaColumns access

    /// <summary>
    /// Creates an instance of <see cref="SqliteProxyLogReader"/> with the supplied inputs.
    /// </summary>
    /// <param name="connections">The connections used for SQLite proxy log reader.</param>
    /// <param name="writer">The writer used for SQLite proxy log reader.</param>
    public SqliteProxyLogReader(SqliteConnectionFactory connections, SqliteProxyLogBatchWriter writer)
    {
        _connections = connections;
        _writer = writer;
    }

    /// <summary>
    /// Checks for the presence of column.
    /// </summary>
    /// <param name="name">The name used for SQLite proxy log reader.</param>
    private bool HasColumn(string name) => _writer.MetaColumns.Contains(name);

    /// <summary>
    /// Returns body by meta ID for the current operation.
    /// </summary>
    /// <param name="metaId">The meta ID used for SQLite proxy log reader.</param>
    /// <param name="ct">A token that cancels the read.</param>
    public async Task<ProxyLogBodyEntity?> GetBodyByMetaIdAsync(long metaId, CancellationToken ct)
    {
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM proxy_logs_body WHERE MetaId = @id";
        cmd.Parameters.AddWithValue("@id", metaId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapBody(reader) : null;
    }

    /// <summary>
    /// Returns meta by ID for the current operation.
    /// </summary>
    /// <param name="metaId">The meta ID used for SQLite proxy log reader.</param>
    /// <param name="ct">A token that cancels the read.</param>
    public async Task<ProxyLogMetaEntity?> GetMetaByIdAsync(long metaId, CancellationToken ct)
    {
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM proxy_logs_meta WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", metaId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapMeta(reader) : null;
    }

    /// <summary>
    /// Handles search SQLite proxy log reader.
    /// </summary>
    /// <param name="page">The page used for SQLite proxy log reader.</param>
    /// <param name="pageSize">The page size used for SQLite proxy log reader.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="level">The level used for SQLite proxy log reader.</param>
    /// <param name="statusCodeMin">The status code min used for SQLite proxy log reader.</param>
    /// <param name="statusCodeMax">The status code max used for SQLite proxy log reader.</param>
    /// <param name="startTime">The start time used for SQLite proxy log reader.</param>
    /// <param name="endTime">The end time used for SQLite proxy log reader.</param>
    /// <param name="keyword">The keyword used for SQLite proxy log reader.</param>
    /// <param name="eventType">The event type used for SQLite proxy log reader.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S2077",
        Justification = "BuildWhereClause selects only fixed SQL predicates. AddSearchParams binds every supplied filter and pagination value.")]
    public async Task<(List<ProxyLogMetaEntity> Items, int TotalCount)> SearchAsync(
        int page, int pageSize,
        string? routeId, string? clusterId, string? level,
        int? statusCodeMin, int? statusCodeMax,
        DateTime? startTime, DateTime? endTime,
        string? keyword, string? eventType,
        CancellationToken ct)
    {
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);

        await using var transaction = conn.BeginTransaction(deferred: true);
        pageSize = RepositoryQueryLimits.Limit(pageSize);
        RepositoryQueryLimits.ValidateFilter(routeId, nameof(routeId));
        RepositoryQueryLimits.ValidateFilter(clusterId, nameof(clusterId));
        RepositoryQueryLimits.ValidateFilter(level, nameof(level));
        RepositoryQueryLimits.ValidateFilter(keyword, nameof(keyword));
        RepositoryQueryLimits.ValidateFilter(eventType, nameof(eventType));

        var where = BuildWhereClause(routeId, clusterId, level, statusCodeMin, statusCodeMax, startTime, endTime, keyword, eventType);

        await using var countCmd = conn.CreateCommand();
        countCmd.Transaction = transaction;
        countCmd.CommandText = $"SELECT COUNT(*) FROM proxy_logs_meta WHERE {where}";
        AddSearchParams(countCmd, routeId, clusterId, level, statusCodeMin, statusCodeMax, startTime, endTime, keyword, eventType);
        var totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));

        var offset = RepositoryQueryLimits.Offset(page, pageSize);
        await using var dataCmd = conn.CreateCommand();
        dataCmd.Transaction = transaction;
        dataCmd.CommandText = $"SELECT * FROM proxy_logs_meta WHERE {where} ORDER BY julianday(Timestamp) DESC, Id DESC LIMIT @lim OFFSET @off";
        dataCmd.Parameters.AddWithValue("@lim", pageSize);
        dataCmd.Parameters.AddWithValue("@off", offset);
        AddSearchParams(dataCmd, routeId, clusterId, level, statusCodeMin, statusCodeMax, startTime, endTime, keyword, eventType);

        var items = new List<ProxyLogMetaEntity>(pageSize);
        await using (var reader = await dataCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                items.Add(MapMeta(reader));
            }
        }

        await transaction.CommitAsync(ct);
        return (items, totalCount);
    }

    // ---- Helpers ----

    /// <summary>
    /// Maps meta to the form expected by the caller.
    /// </summary>
    /// <param name="r">The database reader positioned at the row to map.</param>
    private ProxyLogMetaEntity MapMeta(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(r.GetOrdinal("Id")),
        Timestamp = SafeReadString(r, "Timestamp") ?? string.Empty,
        EventType = SafeReadString(r, "EventType") ?? string.Empty,
        Level = SafeReadString(r, "Level") ?? string.Empty,
        RouteId = SafeReadString(r, "RouteId"),
        ClusterId = SafeReadString(r, "ClusterId"),
        Method = SafeReadString(r, "Method"),
        UpstreamPath = SafeReadString(r, "UpstreamPath"),
        StatusCode = SafeReadInt32(r, "StatusCode"),
        ElapsedMs = SafeReadDouble(r, "ElapsedMs"),
        TraceId = SafeReadString(r, "TraceId"),
        HasRequestBody = SafeReadInt32(r, "HasRequestBody"),
        HasResponseBody = SafeReadInt32(r, "HasResponseBody"),
        DownstreamUrl = SafeReadString(r, "DownstreamUrl"),
    };

    /// <summary>
    /// Maps body to the form expected by the caller.
    /// </summary>
    /// <param name="r">The database reader positioned at the row to map.</param>
    private static ProxyLogBodyEntity MapBody(SqliteDataReader r) => new()
    {
        MetaId = r.GetInt64(r.GetOrdinal("MetaId")),
        Message = ReadString(r, "Message"),
        RequestBody = ReadString(r, "RequestBody"),
        ResponseBody = ReadString(r, "ResponseBody"),
        RequestHeaders = ReadString(r, "RequestHeaders"),
        ResponseHeaders = ReadString(r, "ResponseHeaders"),
        DownstreamBody = ReadString(r, "DownstreamBody"),
        Exception = ReadString(r, "Exception")
    };

    /// <summary>
    /// Reads string for the current operation.
    /// </summary>
    /// <param name="r">The database reader positioned at the row to map.</param>
    /// <param name="name">The name used for SQLite proxy log reader.</param>
    private static string? ReadString(SqliteDataReader r, string name)
    {
        var ordinal = r.GetOrdinal(name);
        return r.IsDBNull(ordinal) ? null : r.GetString(ordinal);
    }

    /// <summary>
    /// Handles safe read string.
    /// </summary>
    /// <param name="r">The database reader positioned at the row to map.</param>
    /// <param name="name">The name used for SQLite proxy log reader.</param>
    private string? SafeReadString(SqliteDataReader r, string name)
        => HasColumn(name) ? ReadString(r, name) : null;

    /// <summary>
    /// Handles safe read int32.
    /// </summary>
    /// <param name="r">The database reader positioned at the row to map.</param>
    /// <param name="name">The name used for SQLite proxy log reader.</param>
    private int SafeReadInt32(SqliteDataReader r, string name)
    {
        if (!HasColumn(name))
        {
            return 0;
        }

        var ordinal = r.GetOrdinal(name);
        return r.IsDBNull(ordinal) ? 0 : r.GetInt32(ordinal);
    }

    /// <summary>
    /// Handles safe read double.
    /// </summary>
    /// <param name="r">The database reader positioned at the row to map.</param>
    /// <param name="name">The name used for SQLite proxy log reader.</param>
    private double SafeReadDouble(SqliteDataReader r, string name)
    {
        if (!HasColumn(name))
        {
            return 0;
        }

        var ordinal = r.GetOrdinal(name);
        return r.IsDBNull(ordinal) ? 0 : r.GetDouble(ordinal);
    }

    /// <summary>
    /// Builds where clause from the supplied inputs.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="level">The level used for SQLite proxy log reader.</param>
    /// <param name="statusCodeMin">The status code min used for SQLite proxy log reader.</param>
    /// <param name="statusCodeMax">The status code max used for SQLite proxy log reader.</param>
    /// <param name="startTime">The start time used for SQLite proxy log reader.</param>
    /// <param name="endTime">The end time used for SQLite proxy log reader.</param>
    /// <param name="keyword">The keyword used for SQLite proxy log reader.</param>
    /// <param name="eventType">The event type used for SQLite proxy log reader.</param>
    private string BuildWhereClause(
        string? routeId, string? clusterId, string? level,
        int? statusCodeMin, int? statusCodeMax,
        DateTime? startTime, DateTime? endTime,
        string? keyword, string? eventType)
    {
        var conditions = new List<string> { "1=1" };
        if (routeId != null && HasColumn("RouteId"))
        {
            conditions.Add("RouteId = @ri");
        }

        if (clusterId != null && HasColumn("ClusterId"))
        {
            conditions.Add("ClusterId = @ci");
        }

        if (level != null)
        {
            conditions.Add("Level = @lv");
        }

        if (statusCodeMin != null && HasColumn("StatusCode"))
        {
            conditions.Add("StatusCode >= @scmin");
        }

        if (statusCodeMax != null && HasColumn("StatusCode"))
        {
            conditions.Add("StatusCode <= @scmax");
        }

        if (startTime != null)
        {
            conditions.Add("julianday(Timestamp) >= julianday(@st)");
        }

        if (endTime != null)
        {
            conditions.Add("julianday(Timestamp) <= julianday(@et)");
        }

        if (keyword != null)
        {
            var kwParts = new List<string>();
            if (HasColumn("UpstreamPath"))
            {
                kwParts.Add("UpstreamPath LIKE @kw");
            }

            if (HasColumn("TraceId"))
            {
                kwParts.Add("TraceId LIKE @kw2");
            }

            if (kwParts.Count > 0)
            {
                conditions.Add($"({string.Join(" OR ", kwParts)})");
            }
        }
        if (eventType != null && HasColumn("EventType"))
        {
            conditions.Add("EventType = @evt");
        }

        return string.Join(" AND ", conditions);
    }

    /// <summary>
    /// Adds search params to the current configuration or collection.
    /// </summary>
    /// <param name="command">The command used for SQLite proxy log reader.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="level">The level used for SQLite proxy log reader.</param>
    /// <param name="statusCodeMin">The status code min used for SQLite proxy log reader.</param>
    /// <param name="statusCodeMax">The status code max used for SQLite proxy log reader.</param>
    /// <param name="startTime">The start time used for SQLite proxy log reader.</param>
    /// <param name="endTime">The end time used for SQLite proxy log reader.</param>
    /// <param name="keyword">The keyword used for SQLite proxy log reader.</param>
    /// <param name="eventType">The event type used for SQLite proxy log reader.</param>
    private void AddSearchParams(
        SqliteCommand command,
        string? routeId, string? clusterId, string? level,
        int? statusCodeMin, int? statusCodeMax,
        DateTime? startTime, DateTime? endTime,
        string? keyword, string? eventType)
    {
        var parameters = command.Parameters;
        if (routeId != null && HasColumn("RouteId"))
        {
            parameters.AddWithValue("@ri", routeId);
        }

        if (clusterId != null && HasColumn("ClusterId"))
        {
            parameters.AddWithValue("@ci", clusterId);
        }

        if (level != null)
        {
            parameters.AddWithValue("@lv", level);
        }

        if (statusCodeMin != null && HasColumn("StatusCode"))
        {
            parameters.AddWithValue("@scmin", statusCodeMin.Value);
        }

        if (statusCodeMax != null && HasColumn("StatusCode"))
        {
            parameters.AddWithValue("@scmax", statusCodeMax.Value);
        }

        if (startTime != null)
        {
            parameters.AddWithValue("@st", StorageTimestamp.Format(startTime.Value));
        }

        if (endTime != null)
        {
            parameters.AddWithValue("@et", StorageTimestamp.Format(endTime.Value));
        }

        if (keyword != null)
        {
            var pattern = $"%{keyword}%";
            if (HasColumn("UpstreamPath"))
            {
                parameters.AddWithValue("@kw", pattern);
            }

            if (HasColumn("TraceId"))
            {
                parameters.AddWithValue("@kw2", pattern);
            }
        }
        if (eventType != null && HasColumn("EventType"))
        {
            parameters.AddWithValue("@evt", eventType);
        }
    }
}

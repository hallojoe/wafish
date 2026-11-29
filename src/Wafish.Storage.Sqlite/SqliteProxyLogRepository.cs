using Microsoft.Data.Sqlite;
using Wafish.Storage;
using Wafish.Storage.Entities;
using Microsoft.Extensions.Logging;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// SQLite implementation of IProxyLogRepository.
/// Thin facade that delegates to focused sub-components:
/// - <see cref="SqliteProxyLogBatchWriter"/> for batch writes
/// - <see cref="SqliteProxyLogReader"/> for paginated queries and detail retrieval
/// - <see cref="SqliteProxyLogAggregator"/> for statistical aggregation
/// </summary>
public sealed class SqliteProxyLogRepository : IProxyLogRepository, IQuotaProxyLogRepository
{
    private readonly SqliteConnectionFactory _connections;
    private readonly SqliteProxyLogBatchWriter _writer;
    private readonly SqliteProxyLogReader _reader;
    private readonly SqliteProxyLogAggregator _aggregator;

    /// <summary>
    /// Creates an instance of <see cref="SqliteProxyLogRepository"/> with the supplied inputs.
    /// </summary>
    /// <param name="connections">The connections used for SQLite proxy log.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public SqliteProxyLogRepository(SqliteConnectionFactory connections, ILogger<SqliteProxyLogRepository> logger)
    {
        _connections = connections;
        _writer = new SqliteProxyLogBatchWriter(connections, logger);
        _reader = new SqliteProxyLogReader(connections, _writer);
        _aggregator = new SqliteProxyLogAggregator(connections, _writer);
    }

    /// <inheritdoc/>
    public async Task WriteBatchAsync(
        IReadOnlyList<ProxyLogMetaEntity> metaEntries,
        IReadOnlyList<ProxyLogBodyEntity?> bodyEntries,
        CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        await _writer.WriteBatchAsync(metaEntries, bodyEntries, ct);
    }

    /// <inheritdoc/>
    public async Task<ProxyLogQuotaResult> WriteBatchWithQuotaAsync(
        IReadOnlyList<ProxyLogMetaEntity> metadata, IReadOnlyList<ProxyLogBodyEntity?> bodies,
        ProxyLogQuota quota, CancellationToken cancellationToken = default)
    {
        await _writer.EnsureInitializedAsync(cancellationToken);
        return await _writer.WriteBatchAsync(metadata, bodies, cancellationToken, quota);
    }

    /// <inheritdoc/>
    public async Task<ProxyLogBodyEntity?> GetBodyByMetaIdAsync(long metaId, CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        return await _reader.GetBodyByMetaIdAsync(metaId, ct);
    }

    /// <inheritdoc/>
    public async Task<ProxyLogMetaEntity?> GetMetaByIdAsync(long metaId, CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        return await _reader.GetMetaByIdAsync(metaId, ct);
    }

    /// <inheritdoc/>
    public async Task<(List<ProxyLogMetaEntity> Items, int TotalCount)> SearchAsync(
        int page, int pageSize,
        string? routeId = null, string? clusterId = null, string? level = null,
        int? statusCodeMin = null, int? statusCodeMax = null,
        DateTime? startTime = null, DateTime? endTime = null,
        string? keyword = null, string? eventType = null,
        CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        return await _reader.SearchAsync(page, pageSize, routeId, clusterId, level,
            statusCodeMin, statusCodeMax, startTime, endTime, keyword, eventType, ct);
    }

    /// <inheritdoc/>
    public async Task CleanupAsync(int metaRetentionDays, int bodyRetentionDays, CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            await using var bodyCmd = conn.CreateCommand();
            bodyCmd.Transaction = tx;
            bodyCmd.CommandTimeout = 60;
            bodyCmd.CommandText = """
                DELETE FROM proxy_logs_body
                WHERE MetaId IN (
                    SELECT m.Id FROM proxy_logs_meta m
                    WHERE julianday(m.Timestamp) < julianday(@bodyCutoff)
                )
                """;
            bodyCmd.Parameters.AddWithValue("@bodyCutoff", StorageTimestamp.Format(_connections.Clock.GetUtcNow().UtcDateTime.AddDays(-bodyRetentionDays)));
            await bodyCmd.ExecuteNonQueryAsync(ct);

            await using var metaCmd = conn.CreateCommand();
            metaCmd.Transaction = tx;
            metaCmd.CommandTimeout = 60;
            metaCmd.CommandText = "DELETE FROM proxy_logs_meta WHERE julianday(Timestamp) < julianday(@metaCutoff)";
            metaCmd.Parameters.AddWithValue("@metaCutoff", StorageTimestamp.Format(_connections.Clock.GetUtcNow().UtcDateTime.AddDays(-metaRetentionDays)));
            await metaCmd.ExecuteNonQueryAsync(ct);

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task CheckpointAsync(CancellationToken ct = default)
    {
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc/>
    public async Task<ProxyLogStatsResult> GetStatsAsync(int recentMinutes, CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        return await _aggregator.GetStatsAsync(recentMinutes, ct);
    }

    /// <inheritdoc/>
    public async Task<List<ProxyLogTrafficBucket>> GetTrafficDataAsync(DateTime startTime, CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        return await _aggregator.GetTrafficDataAsync(startTime, ct);
    }

    /// <inheritdoc/>
    public async Task<List<ProxyLogRouteIssue>> GetTopIssuesAsync(DateTime startTime, int count, CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        return await _aggregator.GetTopIssuesAsync(startTime, count, ct);
    }

    /// <inheritdoc/>
    public async Task<int> GetRecent5xxCountAsync(int minutes, CancellationToken ct = default)
    {
        await _writer.EnsureInitializedAsync(ct);
        return await _aggregator.GetRecent5xxCountAsync(minutes, ct);
    }
}

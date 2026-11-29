using Wafish.Storage;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// SQLite implementation of <see cref="IConfigHistoryRepository"/>.
/// </summary>
public sealed class SqliteConfigHistoryRepository : IConfigHistoryRepository
{
    private readonly SqliteConnectionFactory _connections;
    private bool _initialized;
    private readonly SemaphoreSlim _initLock = new(1, 1);

    /// <summary>
    /// Creates an instance of <see cref="SqliteConfigHistoryRepository"/> with the supplied inputs.
    /// </summary>
    /// <param name="connections">The connections used for SQLite config history.</param>
    public SqliteConfigHistoryRepository(SqliteConnectionFactory connections) => _connections = connections;

    /// <summary>
    /// Initializes the component on first use.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    private async ValueTask EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(ct);

        try
        {
            if (_initialized)
            {
                return;
            }

            await InitializeAsync(ct);
        }
        finally
        {
            _initLock.Release();
        }
    }

    /// <summary>
    /// Initializes SQLite config history before its first use.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    private async Task InitializeAsync(CancellationToken ct)
    {
        await SqliteRepositoryInitializer.EnsureTableExistsAsync(_connections, "yarp_config_history", ct);
        _initialized = true;
    }

    /// <inheritdoc/>
    public async Task<ConfigHistoryEntity?> GetConfigHistoryAsync(string versionId, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM yarp_config_history WHERE version_id = @id";
        cmd.Parameters.AddWithValue("@id", versionId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Map(reader) : null;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ConfigHistoryEntity>> GetConfigHistoryListAsync(int limit = 50, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM yarp_config_history ORDER BY created_at DESC, version_id DESC LIMIT @limit";
        cmd.Parameters.AddWithValue("@limit", RepositoryQueryLimits.Limit(limit));
        var list = new List<ConfigHistoryEntity>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            list.Add(Map(reader));
        }

        return list.AsReadOnly();
    }

    /// <inheritdoc/>
    public async Task SaveConfigHistoryAsync(ConfigHistoryEntity history, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO yarp_config_history (version_id, description, client_ip, config_data, diff_data, created_by, created_at)
            VALUES (@id, @desc, @ip, @cfg, @diff, @cb, @ca)
            ON CONFLICT(version_id) DO UPDATE SET
                description = @desc, client_ip = @ip, config_data = @cfg, diff_data = @diff
            """;
        cmd.Parameters.AddWithValue("@id", history.VersionId);
        cmd.Parameters.AddWithValue("@desc", history.Description ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@ip", history.ClientIp ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@cfg", history.ConfigData);
        cmd.Parameters.AddWithValue("@diff", history.DiffData ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@cb", history.CreatedBy);
        cmd.Parameters.AddWithValue("@ca", StorageTimestamp.Format(history.CreatedAt));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc/>
    public async Task DeleteConfigHistoryAsync(string versionId, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM yarp_config_history WHERE version_id = @id";
        cmd.Parameters.AddWithValue("@id", versionId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc/>
    public async Task DeleteOldConfigHistoryAsync(int keepCount, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM yarp_config_history
            WHERE version_id NOT IN (SELECT version_id FROM yarp_config_history ORDER BY created_at DESC, version_id DESC LIMIT @keep)
            """;
        cmd.Parameters.AddWithValue("@keep", keepCount);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc/>
    public async Task ClearConfigHistoryAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await using var conn = await _connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM yarp_config_history";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Converts the supplied r to the representation used by SQLite config history.
    /// </summary>
    /// <param name="r">The database reader positioned at the row to map.</param>
    private static ConfigHistoryEntity Map(SqliteDataReader r) => new()
    {
        VersionId = r.GetString(0),
        Description = r.IsDBNull(1) ? null : r.GetString(1),
        ClientIp = r.IsDBNull(2) ? null : r.GetString(2),
        ConfigData = r.GetString(3),
        DiffData = r.IsDBNull(4) ? null : r.GetString(4),
        CreatedBy = r.GetString(5),
        CreatedAt = DateTime.Parse(r.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
    };
}

namespace Wafish.Storage.Sqlite;

/// <summary>
/// Coordinates SQLite repository initializer operations for SQLite storage.
/// </summary>
internal static class SqliteRepositoryInitializer
{
    /// <summary>
    /// Makes sure table exists is available before continuing.
    /// </summary>
    /// <param name="connections">The connections used for SQLite repository initializer.</param>
    /// <param name="tableName">The table name used for SQLite repository initializer.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    public static async Task EnsureTableExistsAsync(SqliteConnectionFactory connections, string tableName, CancellationToken ct)
    {
        await using var conn = await connections.CreateConnectionAsync(ct);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name";
        cmd.Parameters.AddWithValue("@name", tableName);
        var exists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
        if (!exists)
        {
            throw new InvalidOperationException($"SQLite schema is not initialized. Missing table: {tableName}");
        }
    }
}

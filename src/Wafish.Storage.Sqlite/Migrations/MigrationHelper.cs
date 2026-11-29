using Microsoft.Data.Sqlite;

namespace Wafish.Storage.Sqlite.Migrations;

/// <summary>
/// Shared helper methods used by migration implementations.
/// </summary>
internal static class MigrationHelper
{
    /// <summary>
    /// Checks the conditions for column exists.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="table">The table used for migration helper.</param>
    /// <param name="column">The column used for migration helper.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    internal static async Task<bool> ColumnExistsAsync(
        SqliteConnection conn, SqliteTransaction transaction, string table, string column, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info(@table) WHERE name = @column";
        cmd.Parameters.AddWithValue("@table", table);
        cmd.Parameters.AddWithValue("@column", column);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    /// <summary>
    /// Adds column if not exists to the current configuration or collection.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="table">The table used for migration helper.</param>
    /// <param name="column">The column used for migration helper.</param>
    /// <param name="definition">The definition used for migration helper.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    internal static async Task AddColumnIfNotExistsAsync(
        SqliteConnection conn, SqliteTransaction transaction, string table, string column, string definition, CancellationToken ct)
    {
        if (!await ColumnExistsAsync(conn, transaction, table, column, ct))
        {
            await ExecuteAsync(conn, transaction, $"ALTER TABLE {table} ADD COLUMN {column} {definition}", ct);
        }
    }

    /// <summary>
    /// Runs the pending migration helper work and reports the result.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="sql">The SQL used for migration helper.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    internal static async Task<int> ExecuteAsync(SqliteConnection conn, SqliteTransaction transaction, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandTimeout = 30;
        cmd.CommandText = sql;
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Runs the pending migration helper work and reports the result.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="sql">The SQL used for migration helper.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    internal static async Task<int> ExecuteAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 30;
        cmd.CommandText = sql;
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Runs scalar string for the current operation.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="sql">The SQL used for migration helper.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    internal static async Task<string?> ExecuteScalarStringAsync(SqliteConnection conn, SqliteTransaction transaction, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandTimeout = 30;
        cmd.CommandText = sql;
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is DBNull or null ? null : result.ToString();
    }
}

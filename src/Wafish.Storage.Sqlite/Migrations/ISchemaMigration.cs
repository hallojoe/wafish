using Microsoft.Data.Sqlite;

namespace Wafish.Storage.Sqlite.Migrations;

/// <summary>
/// Defines a single schema migration step. Migrations are applied in
/// <see cref="Version"/> order and tracked in the <c>schema_migrations</c> table.
/// </summary>
public interface ISchemaMigration
{
    /// <summary>
    /// Numeric version — migrations are applied in ascending order.
    /// </summary>
    int Version { get; }

    /// <summary>
    /// Unique migration identifier (used in schema_migrations.id).
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Human-readable description of this migration.
    /// </summary>
    string Description { get; }

    /// <summary>
    /// Execute the migration DDL/DML inside the provided transaction.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task UpAsync(SqliteConnection conn, SqliteTransaction transaction, CancellationToken ct);
}

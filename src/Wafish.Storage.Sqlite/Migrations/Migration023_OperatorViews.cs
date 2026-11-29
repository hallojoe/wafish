using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;
namespace Wafish.Storage.Sqlite.Migrations;

/// <summary>
/// Adds the database schema changes for operator views.
/// </summary>
internal sealed class Migration023_OperatorViews : ISchemaMigration
{
    public int Version => 23;
    public string Id => "023_operator_views";
    public string Description => "Private named operator views";

    /// <summary>
    /// Applies this schema change to the database within the migration transaction.
    /// </summary>
    /// <param name="connection">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public Task UpAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) => ExecuteAsync(connection, transaction,
        """
        CREATE TABLE operator_views (
            owner TEXT NOT NULL,
            workspace TEXT NOT NULL,
            id TEXT NOT NULL,
            name TEXT NOT NULL,
            settings_json TEXT NOT NULL,
            is_default INTEGER NOT NULL,
            revision INTEGER NOT NULL,
            PRIMARY KEY(owner, workspace, id)
        );
        CREATE UNIQUE INDEX ix_operator_views_name ON operator_views(owner, workspace, name);
        CREATE UNIQUE INDEX ix_operator_views_default ON operator_views(owner, workspace) WHERE is_default = 1;
        """, cancellationToken);
}

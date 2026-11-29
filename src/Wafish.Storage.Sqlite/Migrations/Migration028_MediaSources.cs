using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;
namespace Wafish.Storage.Sqlite.Migrations;
/// <summary>
/// Adds the database schema changes for media sources.
/// </summary>
internal sealed class Migration028_MediaSources : ISchemaMigration
{
    public int Version => 28;
    public string Id => "028_media_sources";
    public string Description => "Named media sources and activation audit";

    /// <summary>
    /// Applies this schema change to the database within the migration transaction.
    /// </summary>
    /// <param name="connection">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public Task UpAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) => ExecuteAsync(connection, transaction,
        """
        CREATE TABLE media_sources (scope TEXT PRIMARY KEY, revision INTEGER NOT NULL, document TEXT NOT NULL);
        CREATE TABLE media_source_audit (id INTEGER PRIMARY KEY AUTOINCREMENT, scope TEXT NOT NULL, revision INTEGER NOT NULL, actor TEXT NOT NULL, operation TEXT NOT NULL, timestamp TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
        """, cancellationToken);
}

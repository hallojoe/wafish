using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;
namespace Wafish.Storage.Sqlite.Migrations;
/// <summary>
/// Adds the database schema changes for visitor providers.
/// </summary>
internal sealed class Migration026_VisitorProviders : ISchemaMigration
{
    public int Version => 26;
    public string Id => "026_visitor_providers";
    public string Description => "Explicit visitor provider drafts and generations";

    /// <summary>
    /// Applies this schema change to the database within the migration transaction.
    /// </summary>
    /// <param name="connection">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public Task UpAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) => ExecuteAsync(connection, transaction,
        """
        CREATE TABLE visitor_providers (scope TEXT PRIMARY KEY, revision INTEGER NOT NULL, document TEXT NOT NULL);
        CREATE TABLE visitor_provider_audit (id INTEGER PRIMARY KEY AUTOINCREMENT, scope TEXT NOT NULL, revision INTEGER NOT NULL, actor TEXT NOT NULL, timestamp TEXT NOT NULL);
        """, cancellationToken);
}

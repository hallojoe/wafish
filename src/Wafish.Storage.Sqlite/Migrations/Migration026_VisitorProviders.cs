using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;
namespace Wafish.Storage.Sqlite.Migrations;
internal sealed class Migration026_VisitorProviders : ISchemaMigration
{
    public int Version => 26;
    public string Id => "026_visitor_providers";
    public string Description => "Explicit visitor provider drafts and generations";
    public Task UpAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) => ExecuteAsync(connection, transaction,
        """
        CREATE TABLE visitor_providers (scope TEXT PRIMARY KEY, revision INTEGER NOT NULL, document TEXT NOT NULL);
        CREATE TABLE visitor_provider_audit (id INTEGER PRIMARY KEY AUTOINCREMENT, scope TEXT NOT NULL, revision INTEGER NOT NULL, actor TEXT NOT NULL, timestamp TEXT NOT NULL);
        """, cancellationToken);
}

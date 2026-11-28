using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;
namespace Wafish.Storage.Sqlite.Migrations;
internal sealed class Migration027_VisitorAccountOperations : ISchemaMigration
{
    public int Version => 27;
    public string Id => "027_visitor_account_operations";
    public string Description => "Idempotent account linking and unlinking receipts";
    public Task UpAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) => ExecuteAsync(connection, transaction,
        """
        CREATE TABLE visitor_account_operations (operation TEXT PRIMARY KEY, site TEXT NOT NULL, account TEXT NOT NULL,
            fingerprint TEXT NOT NULL, result TEXT NOT NULL);
        CREATE INDEX ix_visitor_account_operations_account ON visitor_account_operations(site,account);
        """, cancellationToken);
}

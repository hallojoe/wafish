using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;
namespace Wafish.Storage.Sqlite.Migrations;
/// <summary>
/// Adds the database schema changes for visitor accounts.
/// </summary>
internal sealed class Migration025_VisitorAccounts : ISchemaMigration
{
    public int Version => 25;
    public string Id => "025_visitor_accounts";
    public string Description => "Website-scoped visitor accounts and identities";

    /// <summary>
    /// Applies this schema change to the database within the migration transaction.
    /// </summary>
    /// <param name="connection">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public Task UpAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) => ExecuteAsync(connection, transaction,
        """
        CREATE TABLE visitor_accounts (id TEXT PRIMARY KEY, site TEXT NOT NULL, revision INTEGER NOT NULL, created TEXT NOT NULL, UNIQUE(site,id));
        CREATE TABLE visitor_identities (site TEXT NOT NULL, provider TEXT NOT NULL, issuer TEXT NOT NULL, subject TEXT NOT NULL, account TEXT NOT NULL,
            PRIMARY KEY(site,provider,issuer,subject), FOREIGN KEY(site,account) REFERENCES visitor_accounts(site,id));
        CREATE INDEX ix_visitor_identities_account ON visitor_identities(site,account);
        """, cancellationToken);
}

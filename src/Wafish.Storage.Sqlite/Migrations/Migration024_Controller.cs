using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;
namespace Wafish.Storage.Sqlite.Migrations;
/// <summary>
/// Handles HTTP requests for migration024.
/// </summary>
internal sealed class Migration024_Controller : ISchemaMigration
{
    public int Version => 24;
    public string Id => "024_controller";
    public string Description => "Controller state and bounded audit";

    /// <summary>
    /// Applies this schema change to the database within the migration transaction.
    /// </summary>
    /// <param name="connection">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public Task UpAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) => ExecuteAsync(connection, transaction,
        """
        CREATE TABLE controller_state (id INTEGER PRIMARY KEY CHECK(id=1), revision INTEGER NOT NULL, document TEXT NOT NULL);
        INSERT INTO controller_state VALUES(1,0,'{}');
        CREATE TABLE controller_observations (gateway TEXT PRIMARY KEY, revision INTEGER NOT NULL, report TEXT NOT NULL);
        CREATE TABLE controller_audit (revision INTEGER PRIMARY KEY, actor TEXT NOT NULL, operation TEXT NOT NULL, timestamp TEXT NOT NULL);
        """, cancellationToken);
}

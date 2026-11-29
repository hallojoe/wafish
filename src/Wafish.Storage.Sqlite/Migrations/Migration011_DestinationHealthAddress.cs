using Microsoft.Data.Sqlite;
using static Wafish.Storage.Sqlite.Migrations.MigrationHelper;

namespace Wafish.Storage.Sqlite.Migrations;

/// <summary>
/// Adds the native YARP destination health endpoint address.
/// </summary>
internal sealed class Migration011_DestinationHealthAddress : ISchemaMigration
{
    public int Version => 11;
    public string Id => "011_destination_health_address";
    public string Description => "Add destination health endpoint address";

    /// <inheritdoc/>
    public Task UpAsync(SqliteConnection conn, SqliteTransaction transaction, CancellationToken ct)
        => AddColumnIfNotExistsAsync(conn, transaction, "yarp_destinations", "health", "TEXT", ct);
}

using Wafish.Storage.Sqlite.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// Orchestrates versioned SQLite schema migrations.
/// Discovers <see cref="ISchemaMigration"/> implementations, orders them by
/// <see cref="ISchemaMigration.Version"/>, and applies any that haven't been
/// recorded in the <c>schema_migrations</c> tracking table.
/// </summary>
public sealed class SqliteSchemaMigrator : IHostedService
{
    private readonly SqliteConnectionFactory _connections;
    private readonly ILogger<SqliteSchemaMigrator> _logger;
    private readonly IReadOnlyList<ISchemaMigration> _migrations;

    /// <summary>
    /// Ordered list of all known migrations. Add new migration types here.
    /// </summary>
    private static readonly ISchemaMigration[] AllMigrations =
    [
        new Migration001_CoreTables(),
        new Migration002_PolicyAndAuditTables(),
        new Migration003_LogAndNotificationTables(),
        new Migration004_ColumnAdditions(),
        new Migration005_Indexes(),
        new Migration006_DataBackfill(),
        new Migration007_AITables(),
        new Migration008_ToolCallId(),
        new Migration009_AISettingsTable(),
        new Migration010_PluginConfiguration(),
        new Migration011_DestinationHealthAddress(),
        new Migration012_GatewayPlugins(),
        new Migration013_PluginRuntimeStates(),
        new Migration014_PluginConfigPresets(),
        new Migration015_WebhookSettingsTable(),
        new Migration016_WebhookDeliveryRecords(),
        new Migration017_ConfigurationVersion(),
        new Migration018_RouteActivation(),
        new Migration019_BindingRevision(),
        new Migration020_ProxyLogUtcIndex(),
        new Migration021_UtcTimestamps(),
        new Migration022_ConfigurationReceipts(),
        new Migration023_OperatorViews(),
        new Migration024_Controller(),
        new Migration025_VisitorAccounts(),
        new Migration026_VisitorProviders(),
        new Migration027_VisitorAccountOperations(),
        new Migration028_MediaSources(),
    ];

    /// <summary>
    /// Maps legacy (pre-refactor) migration IDs to the new migration version IDs
    /// so that existing databases don't re-run already-applied migrations.
    /// </summary>
    private static readonly Dictionary<string, string> LegacyIdMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["20260618_001_enterprise_identity_and_history_schema"] = "001_core_tables",
        ["20260619_001_storage_schema_centralization"] = "002_policy_audit_tables",
        ["20260622_001_destination_composite_pk"] = "004_uid_snapshot_columns",
        ["20260625_001_full_yarp_config_json"] = "004_uid_snapshot_columns",
        ["20260707_001_proxy_log_cold_hot_separation"] = "003_log_notification_tables",
        ["20260707_002_proxy_logs_meta_add_event_type"] = "004_uid_snapshot_columns",
        ["20260707_003_proxy_logs_meta_ensure_all_columns"] = "004_uid_snapshot_columns",
    };

    internal static IReadOnlyList<string> MigrationIds => AllMigrations.OrderBy(m => m.Version).Select(m => m.Id).ToArray();

    /// <summary>
    /// Converts migration ID to the expected form.
    /// </summary>
    /// <param name="id">The ID used for SQLite schema migrator.</param>
    internal static string NormalizeMigrationId(string id) => LegacyIdMap.GetValueOrDefault(id, id);

    /// <summary>
    /// Creates an instance of <see cref="SqliteSchemaMigrator"/> with the supplied inputs.
    /// </summary>
    /// <param name="connections">The connections used for SQLite schema migrator.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public SqliteSchemaMigrator(SqliteConnectionFactory connections, ILogger<SqliteSchemaMigrator> logger)
        : this(connections, logger, AllMigrations)
    {
    }

    /// <summary>
    /// Creates an instance of <see cref="SqliteSchemaMigrator"/> with the supplied inputs.
    /// </summary>
    /// <param name="connections">The connections used for SQLite schema migrator.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="migrations">The migrations used for SQLite schema migrator.</param>
    internal SqliteSchemaMigrator(SqliteConnectionFactory connections, ILogger<SqliteSchemaMigrator> logger,
        IReadOnlyList<ISchemaMigration> migrations)
    {
        _connections = connections;
        _logger = logger;
        _migrations = migrations;
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
        => await RunMigrationAsync(cancellationToken);

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Run all pending schema migrations. Called lazily by
    /// <see cref="SqliteConnectionFactory"/> on first connection use, or directly by
    /// the host when registered as <see cref="IHostedService"/>.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task RunMigrationAsync(CancellationToken cancellationToken = default)
    {
        // Use CreateRawConnection to avoid deadlock (CreateConnection awaits migration).
        await using var conn = _connections.CreateRawConnection();
        await conn.OpenAsync(cancellationToken);

        // Reduce "database is locked" stalls during concurrent access / recovery.
        await ExecutePragmaAsync(conn, "PRAGMA busy_timeout=30000;", cancellationToken);
        // Auto-checkpoint WAL every 1000 pages to prevent unbounded WAL file growth.
        await ExecutePragmaAsync(conn, "PRAGMA wal_autocheckpoint=1000;", cancellationToken);

        await EnsureMigrationTableAsync(conn, cancellationToken);
        await MarkLegacyMigrationsAsync(conn, cancellationToken);

        foreach (var migration in _migrations.OrderBy(m => m.Version))
        {
            if (await IsMigrationAppliedAsync(conn, migration.Id, cancellationToken))
            {
                continue;
            }

            // Migration006 (data backfill) is time-boxed to 30s
            using var backfillCts = migration is Migration006_DataBackfill
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;
            backfillCts?.CancelAfter(TimeSpan.FromSeconds(30));
            var ct = backfillCts?.Token ?? cancellationToken;

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("SQLite migration running: {MigrationId} — {Description}",
                    migration.Id, migration.Description);
            }

            await using var transaction = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

            try
            {
                await migration.UpAsync(conn, transaction, ct);
                // Record the migration in the same transaction so the marker and schema commit together.
                await MarkMigrationAppliedAsync(conn, transaction, migration.Id, migration.Description, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                await transaction.CommitAsync(cancellationToken);
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("SQLite migration completed: {MigrationId}", migration.Id);
                }
            }
            catch (OperationCanceledException) when (migration is Migration006_DataBackfill && !cancellationToken.IsCancellationRequested)
            {
                // Backfill time-out is non-fatal — commit what was done so far
                try
                {
                    await transaction.CommitAsync(CancellationToken.None);
                }
                catch
                {
                }

                _logger.LogWarning("SQLite data backfill exceeded 30s time limit; remaining rows will be backfilled on next startup");
            }
            catch (Exception ex)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (Exception rbEx)
                {
                    _logger.LogWarning(rbEx, "Failed to roll back migration transaction");
                }

                _logger.LogError(ex, "SQLite migration failed and was rolled back: {MigrationId}", migration.Id);
                throw;
            }
        }
    }

    // ───────────────────────── Migration tracking ─────────────────────────

    /// <summary>
    /// Makes sure migration table is available before continuing.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    private static async Task EnsureMigrationTableAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 30;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                id TEXT PRIMARY KEY,
                description TEXT NOT NULL,
                checksum TEXT,
                applied_at TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Tests for the migration applied condition.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="migrationId">The migration ID used for SQLite schema migrator.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    private static async Task<bool> IsMigrationAppliedAsync(SqliteConnection conn, string migrationId, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 30;
        cmd.CommandText = "SELECT COUNT(*) FROM schema_migrations WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", migrationId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    /// <summary>
    /// Handles mark migration applied.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="migrationId">The migration ID used for SQLite schema migrator.</param>
    /// <param name="description">The description used for SQLite schema migrator.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    private static async Task MarkMigrationAppliedAsync(
        SqliteConnection conn, SqliteTransaction transaction,
        string migrationId, string description, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandTimeout = 30;
        cmd.CommandText = """
            INSERT INTO schema_migrations (id, description, checksum, applied_at)
            VALUES (@id, @desc, @checksum, @at)
            ON CONFLICT(id) DO NOTHING
            """;
        cmd.Parameters.AddWithValue("@id", migrationId);
        cmd.Parameters.AddWithValue("@desc", description);
        cmd.Parameters.AddWithValue("@checksum", DBNull.Value);
        cmd.Parameters.AddWithValue("@at", StorageTimestamp.Format(DateTime.UtcNow));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Maps legacy migration IDs to new IDs so existing databases skip already-applied migrations.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    private static async Task MarkLegacyMigrationsAsync(SqliteConnection conn, CancellationToken ct)
    {
        // Check if any legacy IDs exist
        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandTimeout = 30;
        checkCmd.CommandText = "SELECT id FROM schema_migrations";
        var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var reader = await checkCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                existingIds.Add(reader.GetString(0));
            }
        }

        foreach (var (legacyId, newId) in LegacyIdMap)
        {
            if (existingIds.Contains(legacyId) && !existingIds.Contains(newId))
            {
                await using var insCmd = conn.CreateCommand();
                insCmd.CommandTimeout = 30;
                insCmd.CommandText = """
                    INSERT INTO schema_migrations (id, description, checksum, applied_at)
                    VALUES (@id, @desc, NULL, @at)
                    ON CONFLICT(id) DO NOTHING
                    """;
                insCmd.Parameters.AddWithValue("@id", newId);
                insCmd.Parameters.AddWithValue("@desc", $"Auto-mapped from legacy: {legacyId}");
                insCmd.Parameters.AddWithValue("@at", StorageTimestamp.Format(DateTime.UtcNow));
                await insCmd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    /// <summary>
    /// Runs pragma for the current operation.
    /// </summary>
    /// <param name="conn">The open database connection used for this operation.</param>
    /// <param name="sql">The SQL used for SQLite schema migrator.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    private static async Task ExecutePragmaAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 30;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

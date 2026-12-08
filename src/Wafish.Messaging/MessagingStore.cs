using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Wafish.Storage.Sqlite;

namespace Wafish.Messaging;

/// <summary>
/// Stores website business data and pending queue submissions in the same Wafish SQLite database.
/// </summary>
/// <param name="factory">The host's configured SQLite connection factory.</param>
/// <param name="options">The enabled websites.</param>
public sealed class MessagingStore(SqliteConnectionFactory factory, IOptions<MessagingOptions> options)
{
    private readonly SemaphoreSlim _migrationLock = new(1, 1);
    private volatile bool _initialized;

    public IReadOnlyDictionary<string, MessagingWebsite> Websites => options.Value.Websites;

    internal MessagingRetention Retention => options.Value.Retention;

    /// <summary>
    /// Resolves the enabled website for the current operation.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    internal MessagingWebsite Site(string website) => Websites.TryGetValue(website, out var site)
        ? site : throw new KeyNotFoundException("Messaging is disabled for this website.");

    /// <summary>
    /// Opens an initialized connection and installs App tables on first use.
    /// </summary>
    /// <param name="ct">The operation cancellation token.</param>
    internal async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var db = await factory.CreateConnectionAsync(ct);
        try
        {
            await db.OpenAsync(ct);
            if (!_initialized)
            {
                await _migrationLock.WaitAsync(ct);
                try
                {
                    if (!_initialized)
                    {
                        using var tx = db.BeginTransaction();
                        using var versions = Command(db, tx, "CREATE TABLE IF NOT EXISTS messaging_schema(version INTEGER PRIMARY KEY)");
                        await versions.ExecuteNonQueryAsync(ct);
                        using var current = Command(db, tx, "SELECT coalesce(max(version),0) FROM messaging_schema");
                        var version = (long)(await current.ExecuteScalarAsync(ct))!;
                        if (version == 0)
                        {
                            using var schema = Command(db, tx, Schema);
                            await schema.ExecuteNonQueryAsync(ct);
                        }
                        else if (version != 1)
                        {
                            throw new InvalidOperationException("Unsupported messaging schema version.");
                        }
                        // Older databases can add this optional index without changing their schema contract.
                        using var reviewIndex = Command(db, tx, """
                            CREATE INDEX IF NOT EXISTS messaging_uncertain_history ON messaging_deliveries(site,created DESC,id)
                            WHERE state='uncertain'
                            """);
                        await reviewIndex.ExecuteNonQueryAsync(ct);
                        tx.Commit();
                        _initialized = true;
                    }
                }
                finally
                {
                    _migrationLock.Release();
                }
            }

            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Binds ordered values to SQLite parameters used by the App.
    /// </summary>
    /// <param name="db">The open connection.</param>
    /// <param name="tx">The owning transaction, when present.</param>
    /// <param name="sql">The parameterized statement.</param>
    /// <param name="values">Values for parameters named $p0, $p1, and so on.</param>
    internal static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] values)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters.AddWithValue("$p" + i, values[i] ?? DBNull.Value);
        }

        return command;
    }

    private const string Schema = """
        INSERT INTO messaging_schema VALUES(1);
        CREATE TABLE IF NOT EXISTS messaging_pacing (
          site TEXT NOT NULL, purpose TEXT NOT NULL, next_slot INTEGER NOT NULL, PRIMARY KEY(site,purpose));
        CREATE TABLE IF NOT EXISTS messaging_lists (
          site TEXT NOT NULL, name TEXT NOT NULL, title TEXT NOT NULL, public INTEGER NOT NULL, PRIMARY KEY(site,name));
        CREATE TABLE IF NOT EXISTS messaging_contacts (
          site TEXT NOT NULL, email TEXT COLLATE NOCASE NOT NULL, account TEXT, opted_out INTEGER NOT NULL DEFAULT 0,
          PRIMARY KEY(site,email));
        CREATE TABLE IF NOT EXISTS messaging_withdrawals (
          site TEXT NOT NULL, email TEXT COLLATE NOCASE NOT NULL, list TEXT NOT NULL, PRIMARY KEY(site,email,list));
        CREATE TABLE IF NOT EXISTS messaging_members (
          site TEXT NOT NULL, email TEXT COLLATE NOCASE NOT NULL, list TEXT NOT NULL, PRIMARY KEY(site,email,list),
          FOREIGN KEY(site,email) REFERENCES messaging_contacts(site,email), FOREIGN KEY(site,list) REFERENCES messaging_lists(site,name));
        CREATE INDEX IF NOT EXISTS messaging_members_list ON messaging_members(site,list,email);
        CREATE TABLE IF NOT EXISTS messaging_consent (
          id INTEGER PRIMARY KEY, site TEXT NOT NULL, email TEXT COLLATE NOCASE NOT NULL, action TEXT NOT NULL,
          detail TEXT NOT NULL, recorded INTEGER NOT NULL DEFAULT(unixepoch()));
        CREATE TABLE IF NOT EXISTS messaging_tokens (
          hash TEXT PRIMARY KEY, site TEXT NOT NULL, email TEXT COLLATE NOCASE NOT NULL, purpose TEXT NOT NULL,
          lists TEXT NOT NULL, expires INTEGER NOT NULL, used INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS messaging_tokens_expiry ON messaging_tokens(expires);
        CREATE TABLE IF NOT EXISTS messaging_limits (
          site TEXT NOT NULL, bucket TEXT NOT NULL, hour INTEGER NOT NULL, count INTEGER NOT NULL, PRIMARY KEY(site,bucket,hour));
        CREATE TABLE IF NOT EXISTS messaging_suppression (
          site TEXT NOT NULL, email TEXT COLLATE NOCASE NOT NULL, reason TEXT NOT NULL, PRIMARY KEY(site,email));
        CREATE TABLE IF NOT EXISTS messaging_campaigns (
          id TEXT PRIMARY KEY, site TEXT NOT NULL, title TEXT NOT NULL, lists TEXT NOT NULL, due INTEGER NOT NULL,
          cancelled INTEGER NOT NULL DEFAULT 0, template TEXT NOT NULL, version INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS messaging_audience (
          delivery TEXT PRIMARY KEY, campaign TEXT NOT NULL REFERENCES messaging_campaigns(id), recipient TEXT COLLATE NOCASE NOT NULL, unsubscribe TEXT NOT NULL,
          UNIQUE(campaign,recipient));
        CREATE TABLE IF NOT EXISTS messaging_reviews (
          delivery TEXT NOT NULL, attempt TEXT NOT NULL, decision TEXT NOT NULL, actor TEXT NOT NULL, evidence TEXT NOT NULL,
          completed INTEGER NOT NULL DEFAULT 0, recorded INTEGER NOT NULL DEFAULT(unixepoch()), PRIMARY KEY(delivery,attempt));
        CREATE TABLE IF NOT EXISTS messaging_providers (
          site TEXT NOT NULL, purpose TEXT NOT NULL, profile TEXT NOT NULL, PRIMARY KEY(site,purpose));
        CREATE TABLE IF NOT EXISTS messaging_templates (
          site TEXT NOT NULL, name TEXT NOT NULL, locale TEXT NOT NULL, version INTEGER NOT NULL,
          subject TEXT NOT NULL, plain TEXT NOT NULL, html TEXT, PRIMARY KEY(site,name,locale,version));
        CREATE TABLE IF NOT EXISTS messaging_deliveries (
          id TEXT PRIMARY KEY, site TEXT NOT NULL, client TEXT NOT NULL, request_key TEXT NOT NULL,
          fingerprint TEXT NOT NULL, purpose TEXT NOT NULL, recipient TEXT NOT NULL, template TEXT NOT NULL,
          version INTEGER NOT NULL, profile TEXT NOT NULL, subject TEXT NOT NULL, plain TEXT NOT NULL, html TEXT,
          state TEXT NOT NULL DEFAULT 'queued', created INTEGER NOT NULL DEFAULT(unixepoch()),
          UNIQUE(site,client,request_key));
        CREATE INDEX IF NOT EXISTS messaging_delivery_history ON messaging_deliveries(site,created);
        CREATE TABLE IF NOT EXISTS messaging_outbox (
          id TEXT PRIMARY KEY REFERENCES messaging_deliveries(id), ticket TEXT NOT NULL DEFAULT(lower(hex(randomblob(16)))), due INTEGER NOT NULL DEFAULT(unixepoch()));
        CREATE INDEX IF NOT EXISTS messaging_outbox_due ON messaging_outbox(due,id);
        """;
}

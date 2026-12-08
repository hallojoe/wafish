using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Wafish.Messaging;

/// <summary>
/// Describes a list that a visitor can subscribe to.
/// </summary>
/// <param name="Name">The website template or list identifier.</param>
/// <param name="Title">The display title.</param>
/// <param name="Public">Whether visitors can select the list.</param>
public sealed record SubscriptionList(string Name, string Title, bool Public = true);

/// <summary>
/// Carries a public signup request.
/// </summary>
/// <param name="Email">The destination mailbox.</param>
/// <param name="Lists">The selected website list identifiers.</param>
/// <param name="Locale">The template language tag.</param>
public sealed record SubscriptionRequest(string Email, string[] Lists, string Locale = "en");

/// <summary>
/// Contains the current memberships authorized by a preference token.
/// </summary>
/// <param name="Lists">The selected website list identifiers.</param>
/// <param name="MarketingOptOut">Whether to block all website marketing.</param>
public sealed record SubscriptionPreferences(string[] Lists, bool MarketingOptOut);

/// <summary>
/// Records website-scoped permission and authenticates mailbox actions with opaque tokens.
/// </summary>
/// <param name="store">The website messaging store.</param>
public sealed class Subscriptions(MessagingStore store)
{
    /// <summary>
    /// Creates a list or updates its title and public visibility.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="list">The website subscription list.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task SaveListAsync(string website, SubscriptionList list, CancellationToken ct = default)
    {
        if (!MessagingRules.Key(list.Name) || list.Title is not { Length: > 0 and <= 200 })
        {
            throw new ArgumentException("Invalid subscription list.");
        }
        using var db = await store.OpenAsync(ct);
        using var command = MessagingStore.Command(db, null, """
            INSERT INTO messaging_lists VALUES($p0,$p1,$p2,$p3)
            ON CONFLICT(site,name) DO UPDATE SET title=excluded.title,public=excluded.public
            """, store.Site(website).Origin, list.Name, list.Title, list.Public);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Lists the website audiences available to the caller.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="publicOnly">Whether to select only publicly visible lists.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<List<SubscriptionList>> ListsAsync(string website, bool publicOnly, CancellationToken ct)
    {
        using var db = await store.OpenAsync(ct);
        using var cmd = MessagingStore.Command(db, null, "SELECT name,title,public FROM messaging_lists WHERE site=$p0 AND public>=$p1 ORDER BY name",
            store.Site(website).Origin, publicOnly);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new List<SubscriptionList>();
        while (await reader.ReadAsync(ct))
        {
            result.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
        }
        return result;
    }

    /// <summary>
    /// Queues a confirmation link after validating the public lists and signup limits.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="request">The inputs for this operation.</param>
    /// <param name="clientAddress">The requesting network address used for rate limiting.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task RequestAsync(string website, SubscriptionRequest request, string clientAddress, CancellationToken ct)
    {
        var site = store.Site(website).Origin;
        if (!EmailTemplates.Mailbox(request.Email))
        {
            throw new ArgumentException("Invalid address.");
        }

        EmailTemplates.Locale(request.Locale);
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var lists = await ValidateListsAsync(db, tx, site, request.Lists, true, ct);
        if (lists.Length == 0)
        {
            throw new ArgumentException("Select a list.");
        }

        // Rate limits cover both the requesting address and the destination mailbox.
        if (await AllowAsync(db, tx, site, "ip/" + clientAddress, 30, ct) &&
            await AllowAsync(db, tx, site, "email/" + request.Email.ToUpperInvariant(), 3, ct) &&
            !await SuppressedAsync(db, tx, site, request.Email, ct))
        {
            var token = await TokenAsync(db, tx, site, request.Email, "confirm", lists, 86400, ct);
            var url = site + "/_wafish/messaging/confirm?token=" + token;
            var content = new EmailContent("Confirm your subscription", "Confirm your subscription: " + url);
            await TransactionalEmail.InsertAsync(db, tx, site, "$subscriptions", Guid.NewGuid().ToString("N"), "confirmation",
                MessagePurpose.Transactional, request.Email, "subscription.confirm", new(1, content), ct);
        }

        tx.Commit();
    }

    /// <summary>
    /// Consumes a confirmation token and grants access to the confirmed mailbox preferences.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="token">The opaque mailbox action token.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<string?> ConfirmAsync(string website, string token, CancellationToken ct)
    {
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var request = await ReadTokenAsync(db, tx, site, token, "confirm", ct);
        if (request.Used)
        {
            return null;
        }
        using var update = MessagingStore.Command(db, tx, """
            UPDATE messaging_tokens SET used=1 WHERE hash=$p0;
            INSERT INTO messaging_contacts(site,email) VALUES($p1,$p2)
            ON CONFLICT(site,email) DO NOTHING;
            """, Hash(token), site, request.Email);
        await update.ExecuteNonQueryAsync(ct);
        await AddMembersAsync(db, tx, site, request.Email, request.Lists, "double-opt-in", ct);
        var preference = await TokenAsync(db, tx, site, request.Email, "preferences", [], 30 * 86400, ct);
        tx.Commit();
        return preference;
    }

    /// <summary>
    /// Imports memberships with recorded permission and respects existing withdrawals.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="email">The destination mailbox.</param>
    /// <param name="lists">The selected website list identifiers.</param>
    /// <param name="evidence">The recorded evidence for this change.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task ImportAsync(string website, string email, string[] lists, string evidence, CancellationToken ct)
    {
        if (!EmailTemplates.Mailbox(email) || string.IsNullOrWhiteSpace(evidence) || evidence.Length > 500)
        {
            throw new ArgumentException("Supply an address and recorded permission.");
        }
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var names = await ValidateListsAsync(db, tx, site, lists, false, ct);
        using var contact = MessagingStore.Command(db, tx, "INSERT INTO messaging_contacts(site,email) VALUES($p0,$p1) ON CONFLICT DO NOTHING", site, email);
        await contact.ExecuteNonQueryAsync(ct);
        await AddMembersAsync(db, tx, site, email, names, "import: " + evidence, ct);
        tx.Commit();
    }

    /// <summary>
    /// Reads memberships and the global marketing preference for an authorized mailbox.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="token">The opaque mailbox action token.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task<SubscriptionPreferences> PreferencesAsync(string website, string token, CancellationToken ct)
    {
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction(deferred: true);
        var request = await ReadTokenAsync(db, tx, site, token, "preferences", ct);
        using var cmd = MessagingStore.Command(db, tx, "SELECT list FROM messaging_members WHERE site=$p0 AND email=$p1 ORDER BY list", site, request.Email);
        var lists = new List<string>();
        using (var row = await cmd.ExecuteReaderAsync(ct))
        {
            while (await row.ReadAsync(ct))
            {
                lists.Add(row.GetString(0));
            }
        }
        using var optedOut = MessagingStore.Command(db, tx, "SELECT opted_out FROM messaging_contacts WHERE site=$p0 AND email=$p1", site, request.Email);
        return new(lists.ToArray(), Convert.ToInt32(await optedOut.ExecuteScalarAsync(ct)) != 0);
    }

    /// <summary>
    /// Records the mailbox owner’s selections and invalidates outstanding signup links.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="token">The opaque mailbox action token.</param>
    /// <param name="change">The mailbox owner’s selections.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task UpdatePreferencesAsync(string website, string token, SubscriptionPreferences change, CancellationToken ct)
    {
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var request = await ReadTokenAsync(db, tx, site, token, "preferences", ct);
        var names = await ValidateListsAsync(db, tx, site, change.Lists, true, ct);
        using var update = MessagingStore.Command(db, tx, """
            UPDATE messaging_contacts SET opted_out=$p2 WHERE site=$p0 AND email=$p1;
            INSERT OR IGNORE INTO messaging_withdrawals(site,email,list)
              SELECT site,email,list FROM messaging_members WHERE site=$p0 AND email=$p1 AND list NOT IN
              (SELECT value FROM json_each($p4)) AND list IN (SELECT name FROM messaging_lists WHERE site=$p0 AND public=1);
            DELETE FROM messaging_members WHERE site=$p0 AND email=$p1 AND list IN
              (SELECT name FROM messaging_lists WHERE site=$p0 AND public=1);
            INSERT INTO messaging_consent(site,email,action,detail) VALUES($p0,$p1,'preferences',$p3);
            UPDATE messaging_tokens SET used=1 WHERE site=$p0 AND email=$p1 AND purpose='confirm';
            """, site, request.Email, change.MarketingOptOut, JsonSerializer.Serialize(change), JsonSerializer.Serialize(names));
        await update.ExecuteNonQueryAsync(ct);
        await AddMembersAsync(db, tx, site, request.Email, names, "preferences", ct);
        tx.Commit();
    }

    /// <summary>
    /// Associates the authorized mailbox with an explicitly verified visitor account.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="token">The opaque mailbox action token.</param>
    /// <param name="account">The verified website visitor identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task LinkAccountAsync(string website, string token, string account, CancellationToken ct)
    {
        if (!Storage.VisitorIdentityRules.AccountId(account))
        {
            throw new UnauthorizedAccessException();
        }
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var request = await ReadTokenAsync(db, tx, site, token, "preferences", ct);
        using var link = MessagingStore.Command(db, tx, """
            UPDATE messaging_contacts SET account=$p2 WHERE site=$p0 AND email=$p1 AND (account IS NULL OR account=$p2)
            """, site, request.Email, account);
        if (await link.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new UnauthorizedAccessException();
        }
        using var audit = MessagingStore.Command(db, tx, "INSERT INTO messaging_consent(site,email,action,detail) VALUES($p0,$p1,'link-account',$p2)",
            site, request.Email, account);
        await audit.ExecuteNonQueryAsync(ct);
        tx.Commit();
    }

    /// <summary>
    /// Removes the memberships covered by the link and records their withdrawal.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="token">The opaque mailbox action token.</param>
    /// <param name="ct">The operation cancellation token.</param>
    public async Task UnsubscribeAsync(string website, string token, CancellationToken ct)
    {
        var site = store.Site(website).Origin;
        using var db = await store.OpenAsync(ct);
        using var tx = db.BeginTransaction();
        var request = await ReadTokenAsync(db, tx, site, token, "unsubscribe", ct);
        if (!request.Used)
        {
            using var update = MessagingStore.Command(db, tx, """
                INSERT OR IGNORE INTO messaging_withdrawals(site,email,list) SELECT $p0,$p1,value FROM json_each($p2);
                DELETE FROM messaging_members WHERE site=$p0 AND email=$p1 AND list IN (SELECT value FROM json_each($p2));
                INSERT INTO messaging_consent(site,email,action,detail) VALUES($p0,$p1,'unsubscribe',$p2);
                UPDATE messaging_tokens SET used=1 WHERE hash=$p3 OR (site=$p0 AND email=$p1 AND purpose='confirm');
                """, site, request.Email, JsonSerializer.Serialize(request.Lists), Hash(token));
            await update.ExecuteNonQueryAsync(ct);
        }
        tx.Commit();
    }

    /// <summary>
    /// Validates list visibility and returns distinct names in stable order.
    /// </summary>
    /// <param name="db">The open business database connection.</param>
    /// <param name="tx">The business transaction.</param>
    /// <param name="site">The canonical website origin.</param>
    /// <param name="names">The requested list identifiers.</param>
    /// <param name="publicOnly">Whether to select only publicly visible lists.</param>
    /// <param name="ct">The operation cancellation token.</param>
    internal static async Task<string[]> ValidateListsAsync(SqliteConnection db, SqliteTransaction tx, string site,
        string[] names, bool publicOnly, CancellationToken ct)
    {
        if (names == null || names.Length > 64 || names.Any(name => !MessagingRules.Key(name)))
        {
            throw new ArgumentException("Invalid audience lists.");
        }
        var unique = names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        using var cmd = MessagingStore.Command(db, tx, """
            SELECT count(*) FROM messaging_lists WHERE site=$p0 AND public>=$p1 AND name IN (SELECT value FROM json_each($p2))
            """, site, publicOnly, JsonSerializer.Serialize(unique));
        if ((long)(await cmd.ExecuteScalarAsync(ct))! != unique.Length)
        {
            throw new ArgumentException("Unknown audience list.");
        }
        return unique;
    }

    /// <summary>
    /// Stores a digest and returns the mailbox action token.
    /// </summary>
    /// <param name="db">The open business database connection.</param>
    /// <param name="tx">The business transaction.</param>
    /// <param name="site">The canonical website origin.</param>
    /// <param name="email">The destination mailbox.</param>
    /// <param name="purpose">The policy or action used for this operation.</param>
    /// <param name="lists">The selected website list identifiers.</param>
    /// <param name="lifetime">The token lifetime in seconds.</param>
    /// <param name="ct">The operation cancellation token.</param>
    internal static async Task<string> TokenAsync(SqliteConnection db, SqliteTransaction tx, string site, string email, string purpose,
        string[] lists, long lifetime, CancellationToken ct)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var write = MessagingStore.Command(db, tx, """
            INSERT INTO messaging_tokens(hash,site,email,purpose,lists,expires) VALUES($p0,$p1,$p2,$p3,$p4,unixepoch()+$p5)
            """, Hash(token), site, email, purpose, JsonSerializer.Serialize(lists), lifetime);
        await write.ExecuteNonQueryAsync(ct);
        return token;
    }

    private static async Task<(string Email, string[] Lists, bool Used)> ReadTokenAsync(SqliteConnection db, SqliteTransaction tx,
        string site, string token, string purpose, CancellationToken ct)
    {
        if (token is not { Length: 64 })
        {
            throw new UnauthorizedAccessException();
        }
        using var query = MessagingStore.Command(db, tx, """
            SELECT email,lists,used FROM messaging_tokens WHERE hash=$p0 AND site=$p1 AND purpose=$p2 AND expires>unixepoch()
            """, Hash(token), site, purpose);
        using var row = await query.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct))
        {
            throw new UnauthorizedAccessException();
        }
        return (row.GetString(0), JsonSerializer.Deserialize<string[]>(row.GetString(1))!, row.GetBoolean(2));
    }

    /// <summary>
    /// Records consent and applies memberships subject to previous withdrawals.
    /// </summary>
    /// <param name="db">The open business database connection.</param>
    /// <param name="tx">The business transaction.</param>
    /// <param name="site">The canonical website origin.</param>
    /// <param name="email">The destination mailbox.</param>
    /// <param name="lists">The selected website list identifiers.</param>
    /// <param name="source">The recorded basis for consent.</param>
    /// <param name="ct">The operation cancellation token.</param>
    private static async Task AddMembersAsync(SqliteConnection db, SqliteTransaction tx, string site, string email, string[] lists,
        string source, CancellationToken ct)
    {
        using var command = MessagingStore.Command(db, tx, """
            DELETE FROM messaging_withdrawals WHERE site=$p0 AND email=$p1 AND list IN (SELECT value FROM json_each($p2))
              AND $p3 IN ('preferences','double-opt-in');
            INSERT OR IGNORE INTO messaging_members(site,email,list) SELECT $p0,$p1,value FROM json_each($p2)
              WHERE value NOT IN (SELECT list FROM messaging_withdrawals WHERE site=$p0 AND email=$p1);
            INSERT INTO messaging_consent(site,email,action,detail) VALUES($p0,$p1,$p3,$p2);
            """, site, email, JsonSerializer.Serialize(lists), source);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Checks whether the website has blocked this destination.
    /// </summary>
    /// <param name="db">The open business database connection.</param>
    /// <param name="tx">The business transaction.</param>
    /// <param name="site">The canonical website origin.</param>
    /// <param name="email">The destination mailbox.</param>
    /// <param name="ct">The operation cancellation token.</param>
    internal static async Task<bool> SuppressedAsync(SqliteConnection db, SqliteTransaction tx, string site, string email, CancellationToken ct)
    {
        using var cmd = MessagingStore.Command(db, tx, "SELECT 1 FROM messaging_suppression WHERE site=$p0 AND email=$p1", site, email);
        return await cmd.ExecuteScalarAsync(ct) != null;
    }

    /// <summary>
    /// Consumes one slot in a website signup rate limit.
    /// </summary>
    /// <param name="db">The open business database connection.</param>
    /// <param name="tx">The business transaction.</param>
    /// <param name="site">The canonical website origin.</param>
    /// <param name="bucket">The request or mailbox rate-limit key.</param>
    /// <param name="limit">The maximum requests in the current hour.</param>
    /// <param name="ct">The operation cancellation token.</param>
    private static async Task<bool> AllowAsync(SqliteConnection db, SqliteTransaction tx, string site, string bucket, int limit, CancellationToken ct)
    {
        using var cmd = MessagingStore.Command(db, tx, """
            INSERT INTO messaging_limits VALUES($p0,$p1,unixepoch()/3600,1)
            ON CONFLICT(site,bucket,hour) DO UPDATE SET count=count+1 WHERE count<$p2 RETURNING count
            """, site, Hash(bucket), limit);
        return await cmd.ExecuteScalarAsync(ct) != null;
    }

    /// <summary>
    /// Computes the digest used for token and rate-limit lookups.
    /// </summary>
    /// <param name="value">The value to validate or digest.</param>
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

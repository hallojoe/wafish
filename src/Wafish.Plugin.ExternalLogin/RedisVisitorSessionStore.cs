using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;

namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Atomic session storage. An incomplete refresh requires a new login instead of token reuse.
/// </summary>
internal sealed partial class RedisVisitorSessionStore : ITicketStore, IDisposable
{
    internal const string SessionKey = ".wafish-session";
    internal const string SiteKey = ".wafish-site";
    internal const string ProviderKey = ".wafish-provider";
    private readonly Lazy<Task<ConnectionMultiplexer>> _connection;
    private readonly IDataProtector _protector;
    private readonly ExternalLoginCatalog _catalog;
    private readonly TimeProvider _clock;
    private readonly string _prefix;

    /// <summary>
    /// Creates an instance of <see cref="RedisVisitorSessionStore"/> with the supplied inputs.
    /// </summary>
    /// <param name="connection">The connection used for Redis visitor session store.</param>
    /// <param name="catalog">The catalog used for Redis visitor session store.</param>
    /// <param name="protection">The protection used for Redis visitor session store.</param>
    /// <param name="clock">The clock used to measure time and schedule delays.</param>
    internal RedisVisitorSessionStore(string connection, ExternalLoginCatalog catalog, IDataProtectionProvider protection, TimeProvider clock)
    {
        _catalog = catalog;
        _clock = clock;
        _prefix = KeyPrefix(catalog.Options.Namespace, catalog.Options.UseRedisCluster);
        _protector = protection.CreateProtector("Wafish.ExternalLogin.Session.v1", catalog.Options.Namespace);
        var configuration = ConfigurationOptions.Parse(connection);
        if (catalog.Options.UseRedisCluster && configuration.DefaultDatabase is not (null or 0))
        {
            throw new ArgumentException("Redis Cluster visitor sessions require database zero.");
        }

        configuration.AbortOnConnectFail = false;
        configuration.ConnectTimeout = 5000;
        configuration.AsyncTimeout = 5000;
        configuration.ConnectRetry = 1;
        _connection = new(() => ConnectionMultiplexer.ConnectAsync(configuration));
    }

    /// <summary>
    /// Handles key prefix.
    /// </summary>
    /// <param name="name">The name used for Redis visitor session store.</param>
    /// <param name="cluster">The cluster used for Redis visitor session store.</param>
    internal static string KeyPrefix(string name, bool cluster) => cluster ? name + ":{" + name + "}:session:" : name + ":session:";

    /// <summary>
    /// Handles database Redis visitor session store.
    /// </summary>
    private async Task<IDatabase> Database()
    {
        var database = (await _connection.Value).GetDatabase();
        if (_catalog.Options.UseRedisCluster && await database.KeyExistsAsync(_prefix + "migration"))
        {
            throw new InvalidOperationException("Visitor session migration has not completed.");
        }

        return database;
    }

    /// <inheritdoc/>
    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (await WriteAsync(key, ticket, "new") != 1)
        {
            throw new InvalidOperationException("Visitor session could not be created.");
        }

        return key;
    }

    /// <inheritdoc/>
    public async Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        if (!ValidKey(key) || await WriteAsync(key, ticket, "renew") != 1)
        {
            throw new InvalidOperationException("Visitor session expired or changed during login. Start a new login.");
        }
    }

    /// <summary>
    /// Checks the conditions for valid key.
    /// </summary>
    /// <param name="key">The key used for Redis visitor session store.</param>
    private static bool ValidKey(string key) => key.Length == 64 && key.All(char.IsAsciiHexDigit);

    /// <summary>
    /// Handles index Redis visitor session store.
    /// </summary>
    /// <param name="digest">The digest used for Redis visitor session store.</param>
    private RedisKey Index(string digest) => _prefix + "index:" + digest;

    /// <summary>
    /// Handles barrier Redis visitor session store.
    /// </summary>
    /// <param name="digest">The digest used for Redis visitor session store.</param>
    private RedisKey Barrier(string digest) => _prefix + "revocation:" + digest;

    /// <summary>
    /// Writes Redis visitor session store to the supplied destination.
    /// </summary>
    /// <param name="key">The key used for Redis visitor session store.</param>
    /// <param name="ticket">The ticket used for Redis visitor session store.</param>
    /// <param name="mode">The mode used for Redis visitor session store.</param>
    /// <param name="version">The revision to read, validate, or assign.</param>
    private async Task<long> WriteAsync(string key, AuthenticationTicket ticket, string mode, long version = 0)
    {
        var identity = VisitorSessionIdentity.FromTicket(ticket, _catalog, _clock);
        var site = _catalog.Site(identity.Site);
        var indices = identity.Indexes;
        var account = ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey);
        var revision = ticket.Properties.Items.GetItem(VisitorAccounts.AccountRevisionKey);
        if (revision != null && (!Storage.VisitorIdentityRules.AccountId(account ?? "") ||
            !long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var numericRevision) || numericRevision is < 1 or > 9007199254740991))
        {
            throw new InvalidOperationException("Invalid account session revision.");
        }

        var accountKey = account == null || revision == null ? _prefix + "no-account" : AccountState(site.Origin, account);
        RedisKey[] keys = [_prefix + key, .. indices.Select(Index), .. indices.Select(Barrier), accountKey];
        var expires = (_clock.GetUtcNow() + TimeSpan.FromMinutes(site.AbsoluteMinutes)).ToUnixTimeMilliseconds();
        return (long)await (await Database()).ScriptEvaluateAsync(VisitorSessionScripts.Store, keys,
            [_prefix, mode == "legacy" ? Array.Empty<byte>() : Encode(ticket), expires, site.IdleMinutes * 60000L,
                indices.Length, identity.IssuedMilliseconds, mode, version.ToString(CultureInfo.InvariantCulture), revision ?? "0"]);
    }

    /// <inheritdoc/>
    public async Task<AuthenticationTicket?> RetrieveAsync(string key) => (await ReadAsync(key))?.Ticket;

    /// <summary>
    /// Reads Redis visitor session store for the current operation.
    /// </summary>
    /// <param name="key">The key used for Redis visitor session store.</param>
    internal async Task<VisitorSession?> ReadAsync(string key)
    {
        if (!ValidKey(key))
        {
            return null;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var raw = await (await Database()).ScriptEvaluateAsync(VisitorSessionScripts.Read, [_prefix + key], [_prefix]);
            if (raw.IsNull)
            {
                return null;
            }

            var result = (RedisResult[])raw!;
            AuthenticationTicket? ticket;

            try
            {
                ticket = TicketSerializer.Default.Deserialize(_protector.Unprotect((byte[])result[0]!));
            }
            catch (CryptographicException)
            {
                await RemoveAsync(key);
                return null;
            }

            if (ticket == null)
            {
                await RemoveAsync(key);
                return null;
            }
            if (_catalog.Options.EnableLiveProviders && !_catalog.Accepts(ticket.Properties.Items.GetItem(SiteKey) ?? "",
                ticket.Properties.Items.GetItem(ProviderKey) ?? "", ticket.Properties.Items.GetItem(".wafish-profile")))
            {
                await RemoveAsync(key);
                return null;
            }
            if (_catalog.Options.Sites.Any(s => s.Id == ticket.Properties.Items.GetItem(SiteKey) && s.EnableAccountLinking) &&
                (!Storage.VisitorIdentityRules.AccountId(ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey) ?? "") ||
                !long.TryParse(ticket.Properties.Items.GetItem(VisitorAccounts.AccountRevisionKey), out var accountRevision) || accountRevision < 1))
            {
                await RemoveAsync(key);
                return null;
            }

            var version = (long)result[1];
            if ((long)result[3] == 0)
            {
                long attached;

                try
                {
                    attached = await WriteAsync(key, ticket, "legacy", version);
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                {
                    await RemoveAsync(key);
                    return null;
                }

                if (attached < 0)
                {
                    await RemoveAsync(key);
                    return null;
                }
                if (attached == 0)
                {
                    continue;
                }
            }
            ticket.Properties.Items[SessionKey] = key;
            return new(key, ticket, version, (string?)result[2] ?? "");
        }

        return null;
    }

    /// <inheritdoc/>
    public async Task RemoveAsync(string key)
    {
        if (ValidKey(key))
        {
            await (await Database()).ScriptEvaluateAsync(VisitorSessionScripts.Remove, [_prefix + key], [_prefix]);
        }
    }

    /// <summary>
    /// Handles revoke identity.
    /// </summary>
    /// <param name="session">The session used for Redis visitor session store.</param>
    internal Task<long> RevokeIdentityAsync(VisitorSession session) => RevokeAsync(
        VisitorSessionIdentity.FromTicket(session.Ticket, _catalog, _clock).SubjectIndex, 0, null);

    /// <summary>
    /// Handles revoke provider.
    /// </summary>
    /// <param name="site">The site used for Redis visitor session store.</param>
    /// <param name="provider">The provider used for Redis visitor session store.</param>
    /// <param name="issuer">The issuer used for Redis visitor session store.</param>
    /// <param name="subject">The subject used for Redis visitor session store.</param>
    /// <param name="sid">The sid used for Redis visitor session store.</param>
    /// <param name="issuedMilliseconds">The issued in milliseconds.</param>
    /// <param name="tokenId">The token ID used for Redis visitor session store.</param>
    internal Task<long> RevokeProviderAsync(string site, string provider, string issuer, string? subject, string? sid, long issuedMilliseconds, string tokenId)
    {
        var index = subject == null ? VisitorSessionIdentity.Digest("session", site, provider, issuer, sid) :
            sid == null ? VisitorSessionIdentity.Digest("subject", site, provider, issuer, subject) :
                VisitorSessionIdentity.Digest("subject-session", site, provider, issuer, subject, sid);
        return RevokeAsync(index, issuedMilliseconds, VisitorSessionIdentity.Digest(site, provider, issuer, tokenId));
    }

    /// <summary>
    /// Handles revoke Redis visitor session store.
    /// </summary>
    /// <param name="index">The index used for Redis visitor session store.</param>
    /// <param name="cutoff">The cutoff used for Redis visitor session store.</param>
    /// <param name="replay">The replay used for Redis visitor session store.</param>
    private async Task<long> RevokeAsync(string index, long cutoff, string? replay)
    {
        return (long)await (await Database()).ScriptEvaluateAsync(VisitorSessionScripts.Revoke,
            [Index(index), Barrier(index), _prefix + "logout-replay:" + (replay ?? index)], [_prefix, cutoff, replay == null ? "0" : "1"]);
    }

    /// <summary>
    /// Starts a scope for refresh.
    /// </summary>
    /// <param name="session">The session used for Redis visitor session store.</param>
    /// <param name="owner">The owner used for Redis visitor session store.</param>
    internal async Task<bool> BeginRefreshAsync(VisitorSession session, string owner)
    {
        return (long)await (await Database()).ScriptEvaluateAsync("""
            local account = redis.call('HGET', KEYS[1], 'account')
            if account and (redis.call('HEXISTS', account, 'pending') == 1 or redis.call('HGET', account, 'revision') ~= redis.call('HGET', KEYS[1], 'accountRevision')) then return 0 end
            if redis.call('HGET', KEYS[1], 'version') ~= ARGV[1] or redis.call('HEXISTS', KEYS[1], 'refresh') == 1 then return 0 end
            redis.call('HSET', KEYS[1], 'refresh', ARGV[2])
            return 1
            """, [_prefix + session.Key], [session.Version.ToString(CultureInfo.InvariantCulture), owner]) == 1;
    }

    /// <summary>
    /// Checks the conditions for complete refresh.
    /// </summary>
    /// <param name="session">The session used for Redis visitor session store.</param>
    /// <param name="owner">The owner used for Redis visitor session store.</param>
    internal async Task<bool> CompleteRefreshAsync(VisitorSession session, string owner)
    {
        return (long)await (await Database()).ScriptEvaluateAsync("""
            local account = redis.call('HGET', KEYS[1], 'account')
            if account and (redis.call('HEXISTS', account, 'pending') == 1 or redis.call('HGET', account, 'revision') ~= redis.call('HGET', KEYS[1], 'accountRevision')) then return 0 end
            if redis.call('HGET', KEYS[1], 'version') ~= ARGV[1] or redis.call('HGET', KEYS[1], 'refresh') ~= ARGV[2] then return 0 end
            redis.call('HSET', KEYS[1], 'ticket', ARGV[3])
            redis.call('HINCRBY', KEYS[1], 'version', 1)
            redis.call('HDEL', KEYS[1], 'refresh')
            return 1
            """, [_prefix + session.Key], [session.Version.ToString(CultureInfo.InvariantCulture), owner, Encode(session.Ticket)]) == 1;
    }

    /// <summary>
    /// Handles encode Redis visitor session store.
    /// </summary>
    /// <param name="ticket">The ticket used for Redis visitor session store.</param>
    private byte[] Encode(AuthenticationTicket ticket)
    {
        var bytes = TicketSerializer.Default.Serialize(ticket);
        if (bytes.Length > 65536)
        {
            throw new InvalidOperationException("Visitor session exceeds the storage limit.");
        }

        return _protector.Protect(bytes);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_connection.IsValueCreated)
        {
            _ = _connection.Value.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    t.Result.Dispose();
                }
            }, TaskScheduler.Default);
        }
    }
}

/// <summary>
/// Holds the authentication ticket and version for a visitor session in Redis.
/// </summary>
/// <param name="Key">The key included in this visitor session.</param>
/// <param name="Ticket">The ticket included in this visitor session.</param>
/// <param name="Version">The revision to read, validate, or assign.</param>
/// <param name="RefreshOwner">The refresh owner included in this visitor session.</param>
internal sealed record VisitorSession(string Key, AuthenticationTicket Ticket, long Version, string RefreshOwner);

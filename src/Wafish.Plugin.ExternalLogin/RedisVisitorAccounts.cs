using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;
using Wafish.Storage;
namespace Wafish.Plugin.ExternalLogin;

internal sealed record VisitorLinkIntent(string Session, string Site, string Account, string Provider, long Revision, long Expires);
internal sealed partial class RedisVisitorSessionStore
{
    private string AccountState(string site, string account) => _prefix + "account:" + VisitorSessionIdentity.Digest(site, account);
    private IDataProtector AccountsProtection => _protector.CreateProtector("AccountOperations.v1");
    internal async Task<string> CreateLinkAsync(VisitorLinkIntent intent)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await (await Database()).ScriptEvaluateAsync("""
            local old = redis.call('GET', KEYS[1])
            if old and #old == 64 and string.match(old, '^[0-9A-F]+$') then redis.call('DEL', ARGV[1] .. old) end
            redis.call('SET', KEYS[1], ARGV[2], 'EX', 300)
            redis.call('SET', KEYS[2], ARGV[3], 'EX', 300)
            return 1
            """, [_prefix + "link-owner:" + intent.Session, _prefix + "link:" + nonce],
            [_prefix + "link:", nonce, AccountsProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(intent))]);
        return nonce;
    }
    internal async Task<VisitorLinkIntent?> ConsumeLinkAsync(string nonce)
    {
        if (!ValidKey(nonce)) return null;
        var raw = await (await Database()).StringGetDeleteAsync(_prefix + "link:" + nonce);
        if (raw.IsNull) return null;
        VisitorLinkIntent? intent;
        try { intent = JsonSerializer.Deserialize<VisitorLinkIntent>(AccountsProtection.Unprotect((byte[])raw!)); }
        catch (Exception error) when (error is CryptographicException or JsonException) { return null; }
        if (intent == null || intent.Expires <= _clock.GetUtcNow().ToUnixTimeSeconds()) return null;
        await (await Database()).ScriptEvaluateAsync("if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0",
            [_prefix + "link-owner:" + intent.Session], [nonce]);
        return intent;
    }
    internal async Task<bool> BeginAccountChangeAsync(VisitorAccountMutation mutation)
    {
        var payload = AccountsProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(mutation));
        return (long)await (await Database()).ScriptEvaluateAsync("""
            if redis.call('HEXISTS', KEYS[1], 'pending') == 1 or tonumber(redis.call('HGET', KEYS[1], 'revision') or '0') > tonumber(ARGV[1]) then return 0 end
            redis.call('HSET', KEYS[1], 'pending', ARGV[2], 'operation', ARGV[3])
            redis.call('PERSIST', KEYS[1])
            return 1
            """, [AccountState(mutation.Site, mutation.Account)], [mutation.ExpectedRevision.ToString(CultureInfo.InvariantCulture), payload, mutation.OperationId]) == 1;
    }
    internal async Task<VisitorAccountMutation?> PendingAccountChangeAsync(string site, string account)
    {
        var value = await (await Database()).HashGetAsync(AccountState(site, account), "pending");
        if (value.IsNull) return null;
        VisitorAccountMutation? mutation;
        try { mutation = JsonSerializer.Deserialize<VisitorAccountMutation>(AccountsProtection.Unprotect((byte[])value!)); }
        catch (Exception error) when (error is CryptographicException or JsonException) { throw new InvalidOperationException("Invalid pending account change.", error); }
        if (mutation == null || mutation.Site != site || mutation.Account != account) throw new InvalidOperationException("Invalid pending account change.");
        return mutation;
    }
    internal async Task FinishAccountChangeAsync(string siteId, VisitorAccountMutation mutation, long revision)
    {
        await (await Database()).ScriptEvaluateAsync(VisitorSessionScripts.Helpers + "\n" + """
            if redis.call('HGET', KEYS[1], 'operation') ~= ARGV[2] then return 0 end
            local revision = math.max(tonumber(ARGV[3]), tonumber(redis.call('HGET', KEYS[1], 'revision') or '0'))
            redis.call('HSET', KEYS[1], 'revision', revision)
            redis.call('HDEL', KEYS[1], 'pending', 'operation')
            redis.call('EXPIRE', KEYS[1], 90000)
            for _, key in ipairs(redis.call('ZRANGE', KEYS[2], 0, 127)) do remove(key) end
            redis.call('DEL', KEYS[2]); return 1
            """, [AccountState(mutation.Site, mutation.Account), Index(VisitorSessionIdentity.Digest("account", siteId, mutation.Account))],
            [_prefix, mutation.OperationId, revision.ToString(CultureInfo.InvariantCulture)]);
    }
}

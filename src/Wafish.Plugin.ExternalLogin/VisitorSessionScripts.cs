namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Bounded Redis operations. Session indices contain only opaque keys from this namespace.
/// </summary>
internal static class VisitorSessionScripts
{
    internal const string Helpers = """
        local prefix = ARGV[1]
        local function now()
            local t = redis.call('TIME')
            return t[1] * 1000 + math.floor(t[2] / 1000)
        end
        local function owned(key, kind)
            local start = prefix .. kind
            return key and #key == #start + 64 and string.sub(key, 1, #start) == start and string.match(string.sub(key, #start + 1), '^[0-9A-Fa-f]+$')
        end
        local function unlink(key)
            for i = 1, 4 do
                local index = redis.call('HGET', key, 'idx' .. i)
                if owned(index, 'index:') then redis.call('ZREM', index, key) end
            end
            redis.call('HDEL', key, 'idx1', 'idx2', 'idx3', 'idx4')
        end
        local function remove(key)
            if not owned(key, '') then return end
            unlink(key)
            redis.call('DEL', key)
        end
        """;
    // ARGV: prefix, ticket, absolute, idle, index count, identity issued, mode, expected version.
    // KEYS: session, indices, corresponding revocation barriers.
    internal const string Store = Helpers + "\n" + """
        local mode = ARGV[7]
        local n = tonumber(ARGV[5])
        local absolute = tonumber(ARGV[3])
        if mode ~= 'new' then
            local oldAbsolute = redis.call('HGET', KEYS[1], 'absolute')
            if not oldAbsolute or tonumber(oldAbsolute) <= now() then remove(KEYS[1]); return 0 end
            if mode == 'legacy' then
                if redis.call('HGET', KEYS[1], 'version') ~= ARGV[8] then return 0 end
                if redis.call('HEXISTS', KEYS[1], 'idx1') == 1 then return 0 end
                absolute = tonumber(oldAbsolute)
            end
        end
        if absolute <= now() then return 0 end
        local accountRevision = tonumber(ARGV[9] or '0')
        if accountRevision > 0 then
            local account = KEYS[2 + n * 2]
            if redis.call('HEXISTS', account, 'pending') == 1 or tonumber(redis.call('HGET', account, 'revision') or '0') > accountRevision then return -3 end
        end
        for i = 1, n do
            local barrier = KEYS[1 + n + i]
            if (mode == 'legacy' and redis.call('EXISTS', barrier) == 1) or
               tonumber(redis.call('HGET', barrier, 'before') or '0') >= tonumber(ARGV[6]) then
                if mode == 'legacy' then remove(KEYS[1]) end
                return -2
            end
            local index = KEYS[1 + i]
            redis.call('ZREMRANGEBYSCORE', index, '-inf', now())
            for _, member in ipairs(redis.call('ZRANGE', index, 0, 127)) do
                if not owned(member, '') or redis.call('EXISTS', member) == 0 then redis.call('ZREM', index, member) end
            end
            if redis.call('ZCARD', index) >= 128 and not redis.call('ZSCORE', index, KEYS[1]) then return -1 end
        end
        if mode ~= 'new' then unlink(KEYS[1]) end
        if accountRevision > 0 then
            local account = KEYS[2 + n * 2]
            redis.call('HSET', account, 'revision', accountRevision)
            redis.call('EXPIRE', account, 90000)
            redis.call('HSET', KEYS[1], 'account', account, 'accountRevision', accountRevision)
        end
        if mode ~= 'legacy' then
            redis.call('HSET', KEYS[1], 'ticket', ARGV[2], 'absolute', absolute, 'idle', ARGV[4])
            if mode == 'new' then redis.call('HSET', KEYS[1], 'version', 0)
            else redis.call('HINCRBY', KEYS[1], 'version', 1) end
            redis.call('HDEL', KEYS[1], 'refresh')
            redis.call('PEXPIRE', KEYS[1], math.min(absolute - now(), tonumber(ARGV[4])))
        end
        for i = 1, n do
            local index = KEYS[1 + i]
            redis.call('HSET', KEYS[1], 'idx' .. i, index)
            redis.call('ZADD', index, absolute, KEYS[1])
            redis.call('EXPIRE', index, 90000)
        end
        return 1
        """;
    internal const string Read = Helpers + "\n" + """
        local absolute = redis.call('HGET', KEYS[1], 'absolute')
        if not absolute then return nil end
        local account = redis.call('HGET', KEYS[1], 'account')
        if owned(account, 'account:') and (redis.call('HEXISTS', account, 'pending') == 1 or redis.call('HGET', account, 'revision') ~= redis.call('HGET', KEYS[1], 'accountRevision')) then
            remove(KEYS[1]); return nil
        end
        local remaining = tonumber(absolute) - now()
        if remaining <= 0 then remove(KEYS[1]); return nil end
        redis.call('PEXPIRE', KEYS[1], math.min(remaining, tonumber(redis.call('HGET', KEYS[1], 'idle'))))
        return {redis.call('HGET', KEYS[1], 'ticket'), redis.call('HGET', KEYS[1], 'version'),
            redis.call('HGET', KEYS[1], 'refresh') or '', redis.call('HEXISTS', KEYS[1], 'idx1'), absolute}
        """;
    internal const string Remove = Helpers + "\nremove(KEYS[1]); return 1";
    // KEYS: selected index, its barrier, replay key. ARGV: prefix, issued cutoff, use replay protection.
    internal const string Revoke = Helpers + "\n" + """
        if ARGV[3] == '1' and not redis.call('SET', KEYS[3], '1', 'EX', 600, 'NX') then return -1 end
        local cutoff = tonumber(ARGV[2])
        local previous = tonumber(redis.call('HGET', KEYS[2], 'before') or '0')
        redis.call('HSET', KEYS[2], 'legacy', 1, 'before', math.max(previous, cutoff))
        redis.call('EXPIRE', KEYS[2], 90000)
        local members = redis.call('ZRANGE', KEYS[1], 0, 127)
        for _, key in ipairs(members) do remove(key) end
        redis.call('DEL', KEYS[1])
        return #members
        """;
}

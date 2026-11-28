#!/usr/bin/env python3
"""Offline visitor-session migration. Source keys are never removed or modified."""
import argparse
import hashlib
import os
import re
import time
import urllib.parse

import redis
from redis.cluster import RedisCluster

SNAPSHOT = """
local kind = redis.call('TYPE', KEYS[1]).ok
if kind == 'none' then return {} end
local values
if kind == 'hash' then
    if redis.call('HLEN', KEYS[1]) > 32 then return redis.error_reply('Oversized visitor hash') end
    values = redis.call('HGETALL', KEYS[1])
elseif kind == 'zset' then
    if redis.call('ZCARD', KEYS[1]) > 128 then return redis.error_reply('Oversized visitor index') end
    values = redis.call('ZRANGE', KEYS[1], 0, -1, 'WITHSCORES')
elseif kind == 'string' then
    if redis.call('STRLEN', KEYS[1]) > 131072 then return redis.error_reply('Oversized visitor value') end
    values = {redis.call('GET', KEYS[1])}
else return redis.error_reply('Unknown visitor key type') end
return {kind, redis.call('PTTL', KEYS[1]), redis.call('DUMP', KEYS[1]), values, redis.call('PEXPIRETIME', KEYS[1])}
"""
COPY = """
if redis.call('GET', KEYS[2]) ~= ARGV[1] then return redis.error_reply('Migration ownership changed') end
redis.call('DEL', KEYS[1])
if ARGV[2] == 'string' then redis.call('SET', KEYS[1], ARGV[5])
elseif ARGV[2] == 'hash' then redis.call('HSET', KEYS[1], unpack(ARGV, 5))
elseif ARGV[2] == 'zset' then redis.call('ZADD', KEYS[1], unpack(ARGV, 5))
else return redis.error_reply('Unknown visitor key type') end
if tonumber(ARGV[3]) >= 0 then
    local now = redis.call('TIME')
    local deadline = math.min(tonumber(ARGV[4]), now[1] * 1000 + math.floor(now[2] / 1000) + tonumber(ARGV[3]))
    redis.call('PEXPIREAT', KEYS[1], deadline)
end
return 1
"""
FINISH = "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0"
CLEAR = "if redis.call('GET', KEYS[2]) ~= ARGV[1] then return redis.error_reply('Migration ownership changed') end return redis.call('DEL', KEYS[1])"


def prefixes(namespace):
    if not re.fullmatch(r"[a-z][a-z0-9-]{0,63}", namespace):
        raise ValueError("Invalid visitor namespace")
    return (namespace + ":session:").encode(), (namespace + ":{" + namespace + "}:session:").encode()


def rewrite(key, kind, values, old, new):
    suffix = key[len(old):]
    match = re.fullmatch(rb"(?:(index|revocation|logout-replay|link-owner|link|account):)?([0-9A-Fa-f]{64})", suffix)
    if not key.startswith(old) or not match:
        raise ValueError("Unknown visitor key shape")
    category = match[1]
    expected = b"zset" if category == b"index" else b"string" if category in (b"logout-replay", b"link-owner", b"link") else b"hash"
    if kind != expected:
        raise ValueError("Unexpected visitor key type")
    def reference(value, category=b""):
        if not re.fullmatch(re.escape(old + category) + rb"[0-9A-Fa-f]{64}", value):
            raise ValueError("Visitor reference escapes the source namespace")
        return new + value[len(old):]
    result = list(values)
    if kind == b"hash":
        for index in range(0, len(result), 2):
            if result[index] in (b"idx1", b"idx2", b"idx3", b"idx4"):
                result[index + 1] = reference(result[index + 1], b"index:")
            elif result[index] == b"account":
                result[index + 1] = reference(result[index + 1], b"account:")
    elif kind == b"zset":
        result = [part for index in range(0, len(result), 2) for part in (result[index + 1], reference(result[index]))]
    return new + suffix, result


def migrate(source, target, namespace, source_identity, resume=False, limit=100000):
    old, new = prefixes(namespace)
    marker = new + b"migration"
    ownership = b"copying:" + hashlib.sha256(source_identity.encode()).hexdigest().encode()
    if resume:
        if target.get(marker) != ownership:
            raise ValueError("No matching interrupted migration exists")
        # Rebuild under the fence. Source keys removed between attempts must not reappear.
        removed = 0
        for key in target.scan_iter(match=new + b"*", count=100):
            if key == marker:
                continue
            removed += 1
            if removed > limit:
                raise ValueError("Migration target key limit exceeded")
            target.eval(CLEAR, 2, key, marker, ownership)
    else:
        if next(target.scan_iter(match=new + b"*", count=100), None) is not None:
            raise ValueError("Target namespace is not empty")
        if not target.set(marker, ownership, nx=True):
            raise ValueError("Another migration owns this namespace")
    copied = 0
    seen = set()
    for key in source.scan_iter(match=old + b"*", count=100):
        if key in seen:
            continue
        seen.add(key)
        if len(seen) > limit:
            raise ValueError("Migration key limit exceeded")
        started = time.monotonic()
        snapshot = source.eval(SNAPSHOT, 1, key)
        if not snapshot:
            continue
        kind, ttl, original, values, deadline = snapshot
        destination, rewritten = rewrite(key, kind, values, old, new)
        if len(original) > 262144:
            raise ValueError("Visitor key exceeds migration size limit")
        # A stopped source can expire keys. Any other change invalidates this copy.
        current = source.dump(key)
        if current is None:
            continue
        if current != original:
            raise ValueError("Source changed during migration; stop every gateway")
        remaining = ttl if ttl < 0 else ttl - int((time.monotonic() - started) * 1000) - 1
        if ttl != -1 and remaining <= 0:
            continue
        target.eval(COPY, 2, destination, marker, ownership, kind, remaining, deadline, *rewritten)
        copied += 1
    if target.eval(FINISH, 1, marker, ownership) != 1:
        raise ValueError("Migration ownership changed")
    return copied


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--namespace", required=True)
    parser.add_argument("--gateways-stopped", action="store_true", required=True,
                        help="Confirm every gateway using this namespace is stopped")
    parser.add_argument("--resume", action="store_true")
    parser.add_argument("--max-keys", type=int, default=100000)
    args = parser.parse_args()
    prefixes(args.namespace)
    if not 1 <= args.max_keys <= 1000000:
        raise ValueError("Invalid migration key limit")
    source_url = os.environ["WAFISH_REDIS_SOURCE_URL"]
    target_url = os.environ["WAFISH_REDIS_TARGET_URL"]
    for url in (source_url, target_url):
        parsed = urllib.parse.urlsplit(url)
        if parsed.scheme not in ("redis", "rediss") or parsed.query or parsed.fragment:
            raise ValueError("Use a Redis URL without query or fragment")
    parsed = urllib.parse.urlsplit(source_url)
    identity = f"{parsed.scheme}://{parsed.hostname}:{parsed.port or 6379}{parsed.path}/{args.namespace}"
    with redis.Redis.from_url(source_url, protocol=2, socket_timeout=10) as source, RedisCluster.from_url(target_url, protocol=2, socket_timeout=10) as target:
        copied = migrate(source, target, args.namespace, identity, args.resume, args.max_keys)
    print(f"Migration complete: {copied} keys. Source retained. Enable UseRedisCluster on every gateway before starting traffic.")


if __name__ == "__main__":
    try:
        main()
    except Exception:
        # Connection exceptions can include credentials or private hostnames.
        raise SystemExit("Migration failed. Keep gateways stopped. Correct the configuration or source data. Use --resume only when an interrupted migration marker exists.") from None

# Visitor sessions with Redis Cluster

Set `Gateway:ExternalLogin:UseRedisCluster` to `true` on every gateway using the session namespace.
Use Redis database zero. Configure cluster seed addresses through `RedisConnectionReference` as usual.
StackExchange.Redis discovers the cluster and routes commands to the slot owner.

The default remains `false`. Existing standalone installations retain their current keys.
Cluster mode uses `<namespace>:{<namespace>}:session:`. The hash tag places all namespace keys in one slot.
Session, refresh, logout, linking, and account operations retain their existing Lua atomicity.
A namespace uses one primary. Different namespaces can occupy different slots.
This layout does not distribute one namespace across multiple primaries.
Redis replication and failover durability remain infrastructure concerns.
See the [Redis Cluster specification](https://redis.io/docs/latest/operate/oss_and_stack/reference/cluster-spec/).

## Migrate existing sessions

The migration is offline. Stop every gateway using the namespace before starting.
Retain the same namespace, public origins, account database, and Data Protection keys.
Back up account storage and Redis through your normal operational procedures.
The destination namespace must be empty for the first attempt.

Use Python 3.11 or later. Install the pinned migration dependency in a virtual environment:

```bash
python3 -m venv .venv-visitor-redis
.venv-visitor-redis/bin/pip install -r scripts/visitor-redis-requirements.txt
```

Supply connection URLs through environment variables or your secret manager.
Use `rediss://` for TLS. Certificate verification remains enabled.
The source can select a standalone logical database. The target must use cluster database zero.
Use Redis 7 or later and synchronized server clocks. Migration preserves absolute expiration deadlines.
Do not commit credentials or place them in command arguments.

```bash
# Set WAFISH_REDIS_SOURCE_URL and WAFISH_REDIS_TARGET_URL securely first.
.venv-visitor-redis/bin/python scripts/migrate-visitor-sessions.py \
  --namespace your-namespace --gateways-stopped
```

The script retains source keys. It copies encrypted tickets and pending operations without decrypting them.
It rewrites internal index references and retains expiration limits.
Persistent account recovery records remain persistent. Unknown key shapes or types stop migration.
The default limit is 100,000 keys. Increase `--max-keys` deliberately, up to 1,000,000.

An incomplete target retains a migration marker. Cluster-mode gateways reject session operations while this marker exists.
Keep gateways stopped after failure. Correct the source or configuration, then repeat with `--resume`.
Resume requires the same source endpoint, database, and namespace. Do not remove the marker manually.
Resume discards partial target copies under the marker, then copies the current stopped source again.
Migration succeeds only when the marker is removed by the script.

After success, set the cluster connection and `UseRedisCluster=true` on every gateway before restarting traffic.
Verify login, protected routes, API access, and logout before restoring normal traffic.
Do not run old-layout and cluster-layout gateways together for the same website.

Before target traffic starts, rollback can restore the unchanged source connection and default layout.
After target traffic starts, the source contains stale session and revocation state.
A later rollback must invalidate sessions and preserve authoritative account recovery state.
Do not reopen the retained source snapshot to users.

## Verification

The fixture starts three owned cluster primaries and one standalone instance.
It checks session renewal, refresh ownership, logout, account changes, hash slots, migration, and interruption recovery.
It stops only its own Redis processes.

```bash
dotnet build tests/Wafish.Regression -c Release
WAFISH_REDIS_SERVER=/path/to/redis-server \
  .venv-visitor-redis/bin/python scripts/check-visitor-cluster.py
```

The fixture verifies command routing and atomic operations. It does not certify infrastructure failover durability.

Source: [session store](../src/Wafish.Plugin.ExternalLogin/RedisVisitorSessionStore.cs),
[migration](../scripts/migrate-visitor-sessions.py),
[cluster checks](../tests/Wafish.Regression/VisitorClusterChecks.cs).

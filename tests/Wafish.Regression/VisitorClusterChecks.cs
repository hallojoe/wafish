using System.Diagnostics;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;
using Wafish.Plugin.ExternalLogin;
using Wafish.Storage;

/// <summary>
/// Verifies visitor cluster behavior in the regression runner.
/// </summary>
internal static class VisitorClusterChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool condition, string message) => ClaimsTransformChecks.Check(condition, message);

    /// <summary>
    /// Runs the regression scenarios for visitor cluster.
    /// </summary>
    /// <param name="run">The run used for visitor cluster.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Visitor cluster: opt-in preserves legacy keys and rejects nonzero databases", () =>
        {
            var profile = ExternalLoginChecks.Options(Path.GetTempPath());
            Check(!profile.UseRedisCluster && RedisVisitorSessionStore.KeyPrefix("example", false) == "example:session:", "Legacy session keys changed.");
            Check(RedisVisitorSessionStore.KeyPrefix("example", true) == "example:{example}:session:", "Cluster hash tag changed.");
            profile.UseRedisCluster = true;

            try
            {
                using var invalid = new RedisVisitorSessionStore("127.0.0.1:1,defaultDatabase=1", new(profile), new EphemeralDataProtectionProvider(), TimeProvider.System);
                throw new Exception("Nonzero cluster database accepted.");
            }
            catch (ArgumentException)
            {
            }

            return Task.CompletedTask;
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_CLUSTER") is not { Length: > 0 } cluster)
        {
            return;
        }

        await run("Visitor cluster: sessions, refresh, linking, revocation, and account fences share a slot", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-cluster-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var profile = ExternalLoginChecks.Options(directory);
            profile.Namespace = "cluster-" + Guid.NewGuid().ToString("N");
            profile.UseRedisCluster = true;
            var catalog = new ExternalLoginCatalog(profile);
            var prefix = RedisVisitorSessionStore.KeyPrefix(profile.Namespace, true);
            using var connection = await ConnectionMultiplexer.ConnectAsync(cluster);
            var db = connection.GetDatabase();
            using var store = new RedisVisitorSessionStore(cluster, catalog, DataProtectionProvider.Create(new DirectoryInfo(directory)), TimeProvider.System);

            try
            {
                var ticket = Ticket();
                var first = await store.StoreAsync(ticket);
                var second = await store.StoreAsync(Ticket());
                var session = (await store.ReadAsync(first))!;
                Check(await store.BeginRefreshAsync(session, "owner") && !await store.BeginRefreshAsync(session, "competitor"), "Refresh ownership was not atomic.");
                Check(await store.CompleteRefreshAsync(session, "owner") && !await store.CompleteRefreshAsync(session, "owner"), "Refresh replay succeeded.");
                await store.RenewAsync(first, ticket);
                var intent = new VisitorLinkIntent(first, "https://site.test", new string('A', 32), "local", 1, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds());
                var nonce = await store.CreateLinkAsync(intent);
                Check(await store.ConsumeLinkAsync(nonce) == intent && await store.ConsumeLinkAsync(nonce) == null, "Link intent replay succeeded.");
                var account = new VisitorAccountMutation(Guid.NewGuid().ToString("N"), VisitorAccountMutationKind.Link, "https://site.test", new string('A', 32), 1,
                    new("https://site.test", "local", "https://identity.test/realms/test", "other"));
                Check(await store.BeginAccountChangeAsync(account), "Account fence failed.");
                Check(await store.PendingAccountChangeAsync(account.Site, account.Account) == account, "Pending operation changed.");
                Check(await store.ReadAsync(first) == null && !await store.CompleteRefreshAsync(session, "owner"), "Pending mutation allowed stale access.");
                await store.FinishAccountChangeAsync("website", account, 2);
                Check(await store.ReadAsync(second) == null, "Account revocation retained a session.");
                var replacement = Ticket();
                replacement.Properties.Items[VisitorAccounts.AccountRevisionKey] = "2";
                var key = await store.StoreAsync(replacement);
                var current = (await store.ReadAsync(key))!;
                Check(await store.RevokeIdentityAsync(current) == 1 && await store.ReadAsync(key) == null, "Identity logout failed on cluster.");
                var id = Guid.NewGuid().ToString("N");
                Check(await store.RevokeProviderAsync("website", "local", "https://identity.test/realms/test", "visitor", null, 0, id) == 0 &&
                    await store.RevokeProviderAsync("website", "local", "https://identity.test/realms/test", "visitor", null, 0, id) == -1, "Logout replay fence failed.");
                var keys = Keys(connection, prefix).ToArray();
                var server = connection.GetServer(connection.GetEndPoints().First());
                Check(keys.Length > 0 && keys.Select(key => (int)server.Execute("CLUSTER", "KEYSLOT", key.ToString())).Distinct().Count() == 1, "Visitor keys crossed cluster slots.");
                await db.StringSetAsync(prefix + "migration", "copying:test");

                try
                {
                    await store.StoreAsync(Ticket());
                    throw new Exception("Incomplete migration allowed a session.");
                }
                catch (InvalidOperationException)
                {
                }

                await db.KeyDeleteAsync(prefix + "migration");
            }
            finally
            {
                foreach (var key in Keys(connection, prefix))
                {
                    await db.KeyDeleteAsync(key);
                }

                Directory.Delete(directory, true);
            }
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } standalone)
        {
            return;
        }

        await run("Visitor cluster: offline migration preserves encrypted sessions and resumes interrupted copies", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-migrate-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var profile = ExternalLoginChecks.Options(directory);
            profile.Namespace = "migrate-" + Guid.NewGuid().ToString("N");
            var oldPrefix = RedisVisitorSessionStore.KeyPrefix(profile.Namespace, false);
            var newPrefix = RedisVisitorSessionStore.KeyPrefix(profile.Namespace, true);
            var protection = DataProtectionProvider.Create(new DirectoryInfo(directory));
            using var source = await ConnectionMultiplexer.ConnectAsync(standalone);
            using var target = await ConnectionMultiplexer.ConnectAsync(cluster);
            var oldDb = source.GetDatabase();
            var newDb = target.GetDatabase();
            using var legacy = new RedisVisitorSessionStore(standalone, new(profile), protection, TimeProvider.System);
            profile.UseRedisCluster = true;
            using var migrated = new RedisVisitorSessionStore(cluster, new(profile), protection, TimeProvider.System);

            try
            {
                var handle = await legacy.StoreAsync(Ticket());
                var session = (await legacy.ReadAsync(handle))!;
                await legacy.BeginRefreshAsync(session, "migration-owner");
                var intent = new VisitorLinkIntent(handle, "https://site.test", new string('A', 32), "local", 1, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds());
                var link = await legacy.CreateLinkAsync(intent);
                var pending = new VisitorAccountMutation(Guid.NewGuid().ToString("N"), VisitorAccountMutationKind.Link, "https://site.test", new string('B', 32), 1,
                    new("https://site.test", "local", "https://identity.test/realms/test", "pending"));
                Check(await legacy.BeginAccountChangeAsync(pending), "Migration fixture could not create recovery state.");
                var original = await oldDb.HashGetAsync(oldPrefix + handle, "ticket");
                await oldDb.StringSetAsync(oldPrefix + "invalid", "reject-this-key");
                Check(await Migrate(profile.Namespace, false) != 0 && await newDb.KeyExistsAsync(newPrefix + "migration"), "Failed migration did not retain its fence.");

                try
                {
                    await migrated.ReadAsync(handle);
                    throw new Exception("Partial migration exposed a session.");
                }
                catch (InvalidOperationException)
                {
                }

                await oldDb.KeyDeleteAsync(oldPrefix + "invalid");
                var staleCopy = newPrefix + "link:" + new string('B', 64);
                await newDb.StringSetAsync(staleCopy, "removed-from-source");
                Check(await Migrate(profile.Namespace, true) == 0, "Interrupted migration did not resume.");
                Check(!await newDb.KeyExistsAsync(staleCopy), "Resume retained a key absent from the stopped source.");
                Check(await oldDb.HashGetAsync(oldPrefix + handle, "ticket") == original && await newDb.HashGetAsync(newPrefix + handle, "ticket") == original, "Migration changed encrypted ticket bytes.");
                var sourceTtl = await oldDb.KeyTimeToLiveAsync(oldPrefix + handle);
                var targetTtl = await newDb.KeyTimeToLiveAsync(newPrefix + handle);
                Check(targetTtl > TimeSpan.Zero && targetTtl <= sourceTtl + TimeSpan.FromMilliseconds(50), "Migration extended session expiry.");
                Check(await migrated.PendingAccountChangeAsync(pending.Site, pending.Account) == pending, "Migration lost pending account recovery.");
                var pendingKey = newPrefix + "account:" + VisitorSessionIdentity.Digest(pending.Site, pending.Account);
                Check(await newDb.KeyTimeToLiveAsync(pendingKey) == null, "Migration expired persistent recovery state.");
                await migrated.FinishAccountChangeAsync("website", pending, 2);
                Check(await migrated.PendingAccountChangeAsync(pending.Site, pending.Account) == null, "Migrated account recovery did not complete.");
                var copied = (await migrated.ReadAsync(handle))!;
                Check(copied.RefreshOwner == "migration-owner" && await migrated.CompleteRefreshAsync(copied, "migration-owner"), "Migration lost refresh ownership.");
                Check(await migrated.ConsumeLinkAsync(link) == intent, "Migration lost the protected link intent.");
                Check(await migrated.RevokeIdentityAsync((await migrated.ReadAsync(handle))!) == 1 && await migrated.ReadAsync(handle) == null, "Migrated indices did not revoke the session.");
                Check(await oldDb.KeyExistsAsync(oldPrefix + handle), "Migration deleted source data.");
                Check(await Migrate(profile.Namespace, false) != 0, "Migration overwrote an existing target.");
            }
            finally
            {
                foreach (var key in Keys(source, oldPrefix))
                {
                    await oldDb.KeyDeleteAsync(key);
                }

                foreach (var key in Keys(target, newPrefix))
                {
                    await newDb.KeyDeleteAsync(key);
                }

                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>
    /// Handles ticket visitor cluster.
    /// </summary>
    private static AuthenticationTicket Ticket()
    {
        var ticket = ExternalLoginChecks.Ticket();
        ticket.Properties.Items[VisitorAccounts.AccountKey] = new string('A', 32);
        ticket.Properties.Items[VisitorAccounts.AccountRevisionKey] = "1";
        return ticket;
    }

    /// <summary>
    /// Handles keys visitor cluster.
    /// </summary>
    /// <param name="connection">The connection used for visitor cluster.</param>
    /// <param name="prefix">The prefix used for visitor cluster.</param>
    private static IEnumerable<RedisKey> Keys(ConnectionMultiplexer connection, string prefix) => connection.GetEndPoints().Select(endpoint => connection.GetServer(endpoint))
        .Where(server => server.IsConnected && !server.IsReplica).SelectMany(server => server.Keys(pattern: prefix + "*"));

    /// <summary>
    /// Updates visitor cluster to the current representation.
    /// </summary>
    /// <param name="name">The name used for visitor cluster.</param>
    /// <param name="resume">The resume used for visitor cluster.</param>
    private static async Task<int> Migrate(string name, bool resume)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("WAFISH_REDIS_MIGRATION_PYTHON") ?? "python3")
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.GetFullPath("scripts/migrate-visitor-sessions.py"));
        start.ArgumentList.Add("--namespace");
        start.ArgumentList.Add(name);
        start.ArgumentList.Add("--gateways-stopped");
        if (resume)
        {
            start.ArgumentList.Add("--resume");
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }

        await Task.WhenAll(output, errors);
        return process.ExitCode;
    }
}

using System.Collections.Immutable;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wafish.Dashboard.Infrastructure.Plugin;
using Wafish.Plugins;
using Wafish.Services;
using Wafish.Storage.Entities;
using Wafish.Storage;
using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Yarp.ReverseProxy.Configuration;

/// <summary>
/// Verifies plugin lifecycle contract behavior in the regression runner.
/// </summary>
internal static class PluginLifecycleContractChecks
{
    /// <summary>
    /// Runs the regression scenarios for plugin lifecycle contract.
    /// </summary>
    /// <param name="run">The run used for plugin lifecycle contract.</param>
    public static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Plugin monitoring counts enabled plugins in the request's leased domain", CheckProxyMonitoringAsync);
        await run("Plugin monitoring tracks external installation and persisted enablement", async () =>
        {
            await using var fixture = await ConfigurationTransactionChecks.Fixture.Create(start: false);
            var manager = fixture.App.Services.GetRequiredService<IGatewayPluginManager>();
            var source = Directory.CreateDirectory(Path.Combine(fixture.Directory, "source")).FullName;
            await File.WriteAllTextAsync(Path.Combine(source, "plugin.json"), """
                {"id":"reporter","name":"Reporter","version":"1.0.0","entryAssembly":"Reporter.dll","entryType":"Reporter.Plugin"}
                """);
            Check(manager.InstallPlugin(source).Succeeded, "Installation failed.");
            Check(manager.IsPluginEnabled("REPORTER"), "The installed plugin was missing from enabled membership.");
            Check(manager.SetPluginEnabled("reporter", false).Succeeded, "Disable failed.");
            Check(manager.UpgradePlugin("reporter", source).Succeeded, "Upgrade failed.");
            Check(!manager.IsPluginEnabled("reporter"), "Upgrade re-enabled the plugin.");

            await using var reopened = await ConfigurationTransactionChecks.Fixture.Create(fixture.Directory, start: false);
            var restored = reopened.App.Services.GetRequiredService<IGatewayPluginManager>();
            Check(restored.GetManifest("reporter") != null, "Startup lost the external manifest.");
            Check(!restored.IsPluginEnabled("reporter"), "Startup lost persisted enablement.");
            Check(restored.UninstallPlugin("reporter").Succeeded, "Uninstall failed.");
            Check(!restored.IsPluginEnabled("reporter"), "Removal retained enabled membership.");
        });
        await run("Audit lifetime: shutdown joins lazy loading and accepted writes before releasing storage", async () =>
        {
            var repository = new AuditRepository();
            await using var audit = new ConfigChangeAuditLog(repository, NullLogger<ConfigChangeAuditLog>.Instance);
            audit.RecordSuccess("test", "committed");
            await repository.LoadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var shutdown = audit.DisposeAsync().AsTask();
            Check(!shutdown.IsCompleted && ReferenceEquals(shutdown, audit.DisposeAsync().AsTask()), "Shutdown lost audit ownership.");

            try
            {
                audit.RecordSuccess("late", "rejected");
                throw new Exception("Disposed audit accepted a write.");
            }
            catch (ObjectDisposedException)
            {
            }

            repository.LoadRelease.SetResult();
            await repository.WriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!shutdown.IsCompleted, "Shutdown abandoned an accepted audit write.");
            repository.WriteRelease.SetResult();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
            Check(repository.Writes == 1, "Audit write was lost or repeated.");
            var unused = new AuditRepository();
            await new ConfigChangeAuditLog(unused, NullLogger<ConfigChangeAuditLog>.Instance).DisposeAsync();
            Check(!unused.LoadEntered.Task.IsCompleted, "Disposal started a lazy storage read.");
        });
        await run("Plugin lifecycle contract: repeated reconciliation and partial-start cleanup retain ownership", async () =>
        {
            var resource = new Resource { FailStart = true };
            using var coordinator = Coordinator(resource);
            await coordinator.ReconcileAsync();
            Check(resource.Starts == 1 && resource.Handles == 0 && resource.Stops == 1, "Partial startup leaked handles.");
            resource.FailStart = false;
            await coordinator.ReconcileAsync();
            await coordinator.ReconcileAsync();
            Check(resource.Starts == 2 && resource.Handles == 1, "Repeated reconciliation duplicated startup.");
            await coordinator.StopAsync(default);
            await coordinator.StopAsync(default);
            await coordinator.ReconcileAsync();
            Check(resource.Handles == 0 && resource.Starts == 2, "Stopped coordinator restarted a resource.");
        });
        await run("Plugin lifecycle contract: cancelled partial startup performs uncancelled cleanup", async () =>
        {
            var resource = new Resource { BlockStart = true };
            using var coordinator = Coordinator(resource);
            using var cancellation = new CancellationTokenSource();
            var reconcile = coordinator.ReconcileAsync(cancellation.Token);
            await resource.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();

            try
            {
                await reconcile;
                throw new Exception("Startup cancellation did not propagate.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }

            Check(resource.Handles == 0 && resource.Stops == 1 && !resource.StopTokenWasCancelled, "Cancellation abandoned partial startup ownership.");
        });
        await run("Plugin lifecycle contract: shutdown joins startup and prevents restart after cleanup", async () =>
        {
            var resource = new Resource { BlockStart = true };
            using var coordinator = Coordinator(resource);
            await coordinator.StartAsync(default);
            await resource.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await coordinator.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            await coordinator.ReconcileAsync();
            Check(resource.Starts == 1 && resource.Handles == 0, "Shutdown raced a later startup.");
        });
        await run("Plugin lifecycle contract: stop and health failures do not skip peer cleanup", async () =>
        {
            var good = new Resource();
            var failed = new Resource { FailStop = true, FailHealth = false };
            using var coordinator = Coordinator(good, failed);
            await coordinator.ReconcileAsync();
            failed.FailHealth = true;
            await coordinator.StopAsync(default);
            Check(good.Handles == 0 && failed.Handles == 1 && coordinator.GetRuntimeResources("proxy-log").Any(r => r.Health == PluginResourceHealthStatus.Faulted),
                "Failed stop hid its state or skipped a peer.");
            Check(coordinator.GetRuntimeResources("proxy-log").All(r => r.Message?.Contains("fixture-secret") != true), "Health failure exposed exception details.");
            failed.FailStop = false;
            failed.FailHealth = false;
            await coordinator.StopAsync(default);
            Check(failed.Handles == 0, "Repeated shutdown could not finish failed cleanup.");
        });
    }

    /// <summary>
    /// Checks request attribution across state changes, domain transitions, and failed requests.
    /// </summary>
    private static async Task CheckProxyMonitoringAsync()
    {
        await using var fixture = await ConfigurationTransactionChecks.Fixture.Create(start: false, configure: services =>
        {
            services.AddSingleton<IGatewayPlugin>(new RuntimeDomainTestPlugin("first", true));
            services.AddSingleton<IGatewayPlugin>(new RuntimeDomainTestPlugin("second", true));
            services.AddSingleton<IGatewayPlugin>(new RuntimeDomainTestPlugin("third", true));
            services.AddSingleton<IGatewayPlugin>(new RuntimeDomainTestPlugin("unhealthy", false));
        });
        var services = fixture.App.Services;
        var domains = services.GetRequiredService<PluginRuntimeDomainManager>();
        var manager = services.GetRequiredService<IGatewayPluginManager>();
        var monitor = services.GetRequiredService<IPluginResourceMonitor>();
        var context = new DefaultHttpContext { RequestServices = services };
        Check((await domains.TransitionAsync(["first", "second"])).Succeeded, "Initial domain failed.");

        var reads = fixture.Publisher.ReadCount;
        await domains.InvokeProxyPipelineAsync(context, static _ => Task.CompletedTask);
        Check(fixture.Publisher.ReadCount == reads, "Request monitoring read the gateway configuration.");
        CheckCounts("first", 1);
        CheckCounts("second", 1);
        CheckCounts("third", 0);

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = domains.InvokeProxyPipelineAsync(context, _ => release.Task);
        try
        {
            Check(manager.SetPluginEnabled("FIRST", false).Succeeded, "Disable failed.");
            Check((await domains.TransitionAsync(["second", "third"])).Succeeded, "Replacement domain failed.");
        }
        finally
        {
            release.SetResult();
            await pending;
        }
        CheckCounts("first", 1);
        CheckCounts("second", 2);
        CheckCounts("third", 0);

        Check(manager.SetPluginEnabled("first", true).Succeeded, "Re-enable failed.");
        Check(!(await domains.TransitionAsync(["first", "unhealthy"])).Succeeded, "The unhealthy domain was accepted.");
        var enabledAt = manager.GetPluginStates().Single(state => state.Manifest.Id == "third").EnabledAt;
        Check(enabledAt.HasValue, "The active plugin was missing its activation time.");
        await fixture.Sql("CREATE TRIGGER reject_plugin_state BEFORE INSERT ON gateway_plugins BEGIN SELECT RAISE(ABORT, 'fixture failure'); END;");
        Check(manager.SetPluginEnabled("third", false).Status == PluginStateChangeStatus.StorageFailed, "The state write should fail.");
        Check(manager.GetPluginStates().Single(state => state.Manifest.Id == "third").EnabledAt == enabledAt,
            "The failed write changed the activation time.");

        var error = new IOException("Downstream failure");
        try
        {
            await domains.InvokeProxyPipelineAsync(context, _ => Task.FromException(error));
            throw new InvalidOperationException("The downstream failure was lost.");
        }
        catch (IOException ex) when (ReferenceEquals(ex, error))
        {
        }
        CheckCounts("first", 1);
        CheckCounts("second", 3, 1);
        CheckCounts("third", 1, 1);

        var customManager = DispatchProxy.Create<IGatewayPluginManager, Manager>();
        ((Manager)customManager).DisabledPluginId = "second";
        using var customServices = new ServiceCollection()
            .AddSingleton(customManager)
            .AddSingleton(monitor)
            .BuildServiceProvider();
        context.RequestServices = customServices;
        await domains.InvokeProxyPipelineAsync(context, static _ => Task.CompletedTask);
        CheckCounts("second", 3, 1);
        CheckCounts("third", 2, 1);

        void CheckCounts(string id, long requests, long errors = 0)
        {
            var usage = monitor.GetUsage(id) ?? throw new InvalidOperationException($"Missing usage for {id}.");
            Check(usage.RequestCount == requests, $"{id} recorded {usage.RequestCount} requests. Expected {requests}.");
            Check(usage.ErrorCount == errors, $"{id} recorded {usage.ErrorCount} errors. Expected {errors}.");
        }
    }

    /// <summary>
    /// Handles coordinator plugin lifecycle contract.
    /// </summary>
    /// <param name="resources">The resources used for plugin lifecycle contract.</param>
    private static PluginResourceLifecycleCoordinator Coordinator(params Resource[] resources)
    {
        var manager = DispatchProxy.Create<IGatewayPluginManager, Manager>();
        var publisher = new GatewaySnapshotPublisher();
        publisher.Publish(GatewaySnapshot.Empty with
        {
            Version = 1,
            Routes = [new RouteConfig { RouteId = "contract", Match = new() { Path = "/contract" } }],
            RoutePlugins = ImmutableDictionary<string, ImmutableArray<PluginBindingSnapshot>>.Empty.Add("contract",
                [new("contract", "proxy-log", PluginBindingScope.Route, "contract", "{\"enabled\":true}", 1, 1, 0)])
        });
        return new(manager, new GatewayPluginExecutionPlanProvider(publisher, NullLogger<GatewayPluginExecutionPlanProvider>.Instance), resources,
            NullLogger<PluginResourceLifecycleCoordinator>.Instance);
    }

    /// <summary>
    /// Reads and writes persisted audit data.
    /// </summary>
    private sealed class AuditRepository : IAuditLogRepository
    {
        public TaskCompletionSource LoadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource LoadRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WriteEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WriteRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Writes;

        /// <inheritdoc/>
        public async Task<IReadOnlyList<AuditLogEntity>> GetAuditLogsAsync(int limit = 200, CancellationToken ct = default)
        {
            LoadEntered.TrySetResult();
            await LoadRelease.Task.WaitAsync(ct);
            return [];
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<AuditLogEntity>> GetAuditLogsByTargetAsync(string target, int limit = 50, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AuditLogEntity>>([]);

        /// <inheritdoc/>
        public async Task SaveAuditLogAsync(AuditLogEntity audit, CancellationToken ct = default)
        {
            WriteEntered.TrySetResult();
            await WriteRelease.Task.WaitAsync(ct);
            Interlocked.Increment(ref Writes);
        }

        /// <inheritdoc/>
        public Task DeleteOldAuditLogsAsync(int keepCount, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>
    /// Coordinates manager operations for the test host.
    /// </summary>
    public class Manager : DispatchProxy
    {
        public string? DisabledPluginId { get; set; }

        /// <summary>
        /// Handles the current operation for manager.
        /// </summary>
        /// <param name="targetMethod">The target method used for manager.</param>
        /// <param name="args">The args used for manager.</param>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IGatewayPluginManager.IsPluginEnabled)
                ? !string.Equals((string?)args![0], DisabledPluginId, StringComparison.OrdinalIgnoreCase)
                : null;
    }

    /// <summary>
    /// Coordinates resource operations for the test host.
    /// </summary>
    private sealed class Resource : IPluginRuntimeResource
    {
        public string PluginId => "proxy-log";
        public string ResourceId { get; } = "proxy-log:" + Guid.NewGuid().ToString("N");
        public string ResourceType => "contract-fixture";
        public bool FailStart, BlockStart, FailStop, FailHealth, StopTokenWasCancelled;
        public int Starts, Stops, Handles;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Starts resource and makes it ready for use.
        /// </summary>
        /// <param name="ct">A token that cancels the startup.</param>
        public async ValueTask StartResourceAsync(CancellationToken ct)
        {
            if (Handles != 0)
            {
                return;
            }

            ct.ThrowIfCancellationRequested();
            Starts++;
            Handles++;
            Entered.TrySetResult();
            if (BlockStart)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            if (FailStart)
            {
                throw new IOException("Injected partial startup failure.");
            }
        }

        /// <summary>
        /// Stops resource and waits for its work to finish.
        /// </summary>
        /// <param name="ct">A token that cancels the shutdown.</param>
        public ValueTask StopResourceAsync(CancellationToken ct)
        {
            StopTokenWasCancelled = ct.IsCancellationRequested;
            ct.ThrowIfCancellationRequested();
            Stops++;
            if (FailStop)
            {
                throw new IOException("Injected stop failure.");
            }

            Handles = 0;
            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Reports the current health of resource for the host to monitor.
        /// </summary>
        /// <param name="ct">A token that cancels the health check.</param>
        public ValueTask<PluginRuntimeResourceSnapshot> CheckHealthAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (FailHealth)
            {
                throw new IOException("fixture-secret");
            }

            return ValueTask.FromResult(new PluginRuntimeResourceSnapshot(ResourceId, ResourceType, Handles > 0,
                Handles > 0 ? PluginResourceHealthStatus.Healthy : PluginResourceHealthStatus.Stopped, null, null, null, new Dictionary<string, long>()));
        }
    }

    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}

using System.Collections.Immutable;
using System.Reflection;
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
        /// <summary>
        /// Handles the current operation for manager.
        /// </summary>
        /// <param name="targetMethod">The target method used for manager.</param>
        /// <param name="args">The args used for manager.</param>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name == nameof(IGatewayPluginManager.IsPluginEnabled) ? true : null;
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

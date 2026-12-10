using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wafish.Services;
using Wafish.Storage;
using Yarp.ReverseProxy.Model;
using Wafish.Plugins;

namespace Wafish.Dashboard.Infrastructure.Plugin;

/// <summary>
/// Defines the operations that callers use for plugin runtime domain manager.
/// </summary>
public interface IPluginRuntimeDomainManager
{
    PluginRuntimeDomain Current { get; }

    /// <summary>
    /// Prepares plugin runtime domain manager for the next stage.
    /// </summary>
    /// <param name="enabledPluginIds">The enabled plugin IDs used for plugin runtime domain manager.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<PluginRuntimeDomainPreparation> PrepareAsync(
        IReadOnlyCollection<string> enabledPluginIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Prepares and applies a new state for plugin runtime domain manager.
    /// </summary>
    /// <param name="enabledPluginIds">The enabled plugin IDs used for plugin runtime domain manager.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<PluginRuntimeTransitionResult> TransitionAsync(
        IReadOnlyCollection<string> enabledPluginIds,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Reports the outcome of the plugin runtime transition operation.
/// </summary>
/// <param name="Succeeded">The succeeded included in this plugin runtime transition result.</param>
/// <param name="Error">The optional error for this operation.</param>
public sealed record PluginRuntimeTransitionResult(bool Succeeded, string? Error = null);

/// <summary>
/// Owns a plugin generation and keeps its resources alive while requests hold leases.
/// </summary>
public sealed class PluginRuntimeDomain : IAsyncDisposable
{
    private readonly IReadOnlyList<IAsyncDisposable> _externalLoads;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _activeRequests;
    private int _retired;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;

    /// <summary>
    /// Creates an instance of <see cref="PluginRuntimeDomain"/> with the supplied inputs.
    /// </summary>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="plugins">The plugins used for plugin runtime domain.</param>
    /// <param name="middleware">The next component in the HTTP request pipeline.</param>
    /// <param name="proxyPipeline">The next component in the HTTP request pipeline.</param>
    /// <param name="externalLoads">The external loads used for plugin runtime domain.</param>
    /// <param name="dashboardBuilder">The optional dashboard builder for this operation.</param>
    internal PluginRuntimeDomain(
        IServiceProvider services,
        IReadOnlyDictionary<string, IGatewayPlugin> plugins,
        RequestDelegate middleware,
        RequestDelegate proxyPipeline,
        IReadOnlyList<IAsyncDisposable> externalLoads,
        PluginDashboardBuilder? dashboardBuilder = null)
    {
        Services = services;
        Plugins = plugins;
        Middleware = middleware;
        ProxyPipeline = proxyPipeline;
        _externalLoads = externalLoads;
        DashboardBuilder = dashboardBuilder ?? new PluginDashboardBuilder();
    }

    internal RequestDelegate TerminalRoutePipeline { get; init; } = _ => Task.CompletedTask;

    internal RequestDelegate RedirectPipeline { get; init; } = _ => Task.CompletedTask;

    internal long Generation { get; set; }
    internal int ActiveRequests => Math.Max(0, Volatile.Read(ref _activeRequests));
    public IServiceProvider Services { get; }
    public IReadOnlyDictionary<string, IGatewayPlugin> Plugins { get; }
    public RequestDelegate Middleware { get; }
    public RequestDelegate ProxyPipeline { get; }
    public PluginDashboardBuilder DashboardBuilder { get; }

    /// <summary>
    /// Acquires a request lease if the generation can still accept new work.
    /// </summary>
    /// <param name="lease">Receives a lease that the request must release when it finishes.</param>
    public bool TryAcquire(out PluginRuntimeDomainLease lease)
    {
        lease = default;
        if (Volatile.Read(ref _retired) != 0)
        {
            return false;
        }

        // Count the request first, then check whether retirement started during acquisition.
        Interlocked.Increment(ref _activeRequests);
        if (Volatile.Read(ref _retired) == 0)
        {
            lease = new PluginRuntimeDomainLease(this);
            return true;
        }

        Release();
        return false;
    }

    /// <summary>
    /// Stops new leases and waits for active requests before disposing the generation.
    /// </summary>
    internal ValueTask RetireAndDisposeAsync() => DisposeAsync();

    /// <summary>
    /// Releases a request lease and signals completion when the retired generation drains.
    /// </summary>
    internal void Release()
    {
        if (Interlocked.Decrement(ref _activeRequests) == 0 && Volatile.Read(ref _retired) != 0)
        {
            _drained.TrySetResult();
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            return new ValueTask(_disposeTask ??= DisposeOwnedAsync());
        }
    }

    /// <summary>
    /// Releases resources held by owned.
    /// </summary>
    private async Task DisposeOwnedAsync()
    {
        if (Interlocked.Exchange(ref _retired, 1) == 0 && Volatile.Read(ref _activeRequests) == 0)
        {
            _drained.TrySetResult();
        }
        await _drained.Task;
        await Task.Yield();
        var failures = new List<Exception>();

        foreach (var load in _externalLoads.Reverse())
        {
            try
            {
                await load.DisposeAsync();
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }

        try
        {
            if (Services is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync();
            }
            else if (Services is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        catch (Exception ex)
        {
            failures.Add(ex);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("Plugin domain disposal failed.", failures);
        }
    }

    internal static PluginRuntimeDomain Empty => new(
        new ServiceCollection().BuildServiceProvider(),
        new Dictionary<string, IGatewayPlugin>(StringComparer.OrdinalIgnoreCase),
        _ => Task.CompletedTask,
        _ => Task.CompletedTask,
        []);
}

/// <summary>
/// Keeps plugin runtime domain resources available until the holder releases them.
/// </summary>
public readonly struct PluginRuntimeDomainLease : IDisposable
{
    private readonly Ownership? _ownership;

    /// <summary>
    /// Creates an instance of <see cref="PluginRuntimeDomainLease"/> with the supplied inputs.
    /// </summary>
    /// <param name="domain">The domain used for plugin runtime domain lease.</param>
    internal PluginRuntimeDomainLease(PluginRuntimeDomain domain) => _ownership = new(domain);

    /// <inheritdoc/>
    public void Dispose() => _ownership?.Release();

    /// <summary>
    /// Releases the generation once even if several copies of the lease are disposed.
    /// </summary>
    /// <param name="domain">The domain included in this ownership.</param>
    private sealed class Ownership(PluginRuntimeDomain domain)
    {
        private PluginRuntimeDomain? _domain = domain;

        /// <summary>
        /// Releases ownership so it can be reused or cleaned up.
        /// </summary>
        public void Release() => Interlocked.Exchange(ref _domain, null)?.Release();
    }
}

/// <summary>
/// Holds a prepared plugin generation until configuration commits or the caller discards it.
/// </summary>
public sealed class PluginRuntimeDomainPreparation : IAsyncDisposable
{
    private readonly PluginRuntimeDomainManager _owner;
    private PluginRuntimeDomain? _candidate;
    private int _committed;

    /// <summary>
    /// Creates an instance of <see cref="PluginRuntimeDomainPreparation"/> with the supplied inputs.
    /// </summary>
    /// <param name="owner">The owner used for plugin runtime domain preparation.</param>
    /// <param name="candidate">The candidate used for plugin runtime domain preparation.</param>
    internal PluginRuntimeDomainPreparation(PluginRuntimeDomainManager owner, PluginRuntimeDomain candidate)
    {
        _owner = owner;
        _candidate = candidate;
    }

    public PluginRuntimeDomain Candidate => _candidate ?? throw new ObjectDisposedException(nameof(PluginRuntimeDomainPreparation));

    /// <summary>
    /// Reports the current health of plugin runtime domain preparation for the host to monitor.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the health check.</param>
    public async Task<PluginHealthProbeResult> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        foreach (var plugin in Candidate.Plugins.Values)
        {
            if (plugin is not IPluginHealthProbe probe)
            {
                continue;
            }

            var result = await probe.CheckHealthAsync(cancellationToken);
            if (result.Status == PluginHealthStatus.Unhealthy)
            {
                return result;
            }
        }

        return new PluginHealthProbeResult(PluginHealthStatus.Healthy, "Plugin runtime domain is ready.", DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Commits plugin runtime domain preparation so callers can use the new state.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var candidate = _candidate ?? throw new ObjectDisposedException(nameof(PluginRuntimeDomainPreparation));
        if (Interlocked.Exchange(ref _committed, 1) != 0)
        {
            throw new InvalidOperationException("The plugin runtime domain preparation was already committed.");
        }

        _candidate = null;

        try
        {
            await _owner.CommitAsync(candidate);
        }
        catch
        {
            await candidate.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        var candidate = Interlocked.Exchange(ref _candidate, null);
        if (candidate != null && Volatile.Read(ref _committed) == 0)
        {
            await candidate.DisposeAsync();
        }
    }
}

/// <summary>
/// Builds and activates the initial plugin generation when the gateway starts.
/// </summary>
/// <param name="plugins">The plugins included in this plugin runtime domain initializer.</param>
/// <param name="runtimeDomains">The runtime domains included in this plugin runtime domain initializer.</param>
/// <param name="pluginConfigRepository">The repository used to access plugin configuration data.</param>
/// <param name="logger">The logger used to record events and failures.</param>
public sealed class PluginRuntimeDomainInitializer(
    IGatewayPluginManager plugins,
    IPluginRuntimeDomainManager runtimeDomains,
    IPluginConfigurationRepository pluginConfigRepository,
    ILogger<PluginRuntimeDomainInitializer> logger) : IHostedService
{
    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Clean up stale plugin bindings for plugins that no longer exist
        try
        {
            var knownIds = plugins.GetAllManifests().Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var bindings = await pluginConfigRepository.GetBindingsAsync(cancellationToken);
            var stale = bindings.Where(b => !knownIds.Contains(b.PluginId)).ToArray();
            if (stale.Length > 0)
            {
                foreach (var s in stale)
                {
                    logger.LogWarning("Removing stale binding '{BindingId}' for removed plugin '{PluginId}'.", s.Id, s.PluginId);
                    await pluginConfigRepository.DeleteBindingAsync(s.Id, cancellationToken);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to clean up stale plugin bindings during startup.");
        }

        var enabled = plugins.GetAllManifests()
            .Where(manifest => plugins.IsPluginEnabled(manifest.Id))
            .Select(manifest => manifest.Id)
            .ToArray();
        var result = await runtimeDomains.TransitionAsync(enabled, cancellationToken);
        if (!result.Succeeded)
        {
            logger.LogError("Initial plugin runtime domain could not be activated: {Error}", result.Error);
        }
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Publishes replacement plugin generations and lets in-flight requests drain before disposal.
/// </summary>
public sealed partial class PluginRuntimeDomainManager : IPluginRuntimeDomainManager, IAsyncDisposable
{
    private static readonly object PipelineContinuationKey = new();
    private static readonly object RequestDomainKey = new();

    private readonly IServiceProvider _rootServices;
    private readonly Dictionary<string, IGatewayPlugin> _firstPartyPlugins;
    private readonly ExternalGatewayPluginHost _externalHost;
    private readonly ILogger<PluginRuntimeDomainManager> _logger;
    private PluginRuntimeDomain _current = PluginRuntimeDomain.Empty;
    private readonly object _lifecycleGate = new();
    private readonly HashSet<Task> _retirements = [];
    private readonly CancellationTokenSource _watchCancellation = new();
    private Task _watchTask = Task.CompletedTask;
    private Task? _shutdownTask;
    private bool _stopping;

    private const int PostTransitionWatchMinimumRequests = 10;
    private const double PostTransitionWatchErrorRateThreshold = 0.05;
    private static readonly TimeSpan PostTransitionWatchWindow = TimeSpan.FromSeconds(30);
    private int _postTransitionWatchRunning;

    /// <summary>
    /// Creates an instance of <see cref="PluginRuntimeDomainManager"/> with the supplied inputs.
    /// </summary>
    /// <param name="rootServices">The service provider used to resolve dependencies.</param>
    /// <param name="externalHost">The external host used for plugin runtime domain manager.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public PluginRuntimeDomainManager(
        IServiceProvider rootServices,
        ExternalGatewayPluginHost externalHost,
        ILogger<PluginRuntimeDomainManager> logger)
    {
        _rootServices = rootServices;
        _drainClock = rootServices.GetService<TimeProvider>() ?? TimeProvider.System;
        _firstPartyPlugins = rootServices.GetServices<IGatewayPlugin>()
            .ToDictionary(x => x.PluginId, StringComparer.OrdinalIgnoreCase);
        _externalHost = externalHost;
        _logger = logger;
    }

    public PluginRuntimeDomain Current => Volatile.Read(ref _current);

    /// <summary>
    /// Handles invoke middleware.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    public Task InvokeMiddlewareAsync(HttpContext context, RequestDelegate next) =>
        InvokeCurrentPipelineAsync(context, domain => domain.Middleware, next);

    /// <summary>
    /// Handles invoke proxy pipeline.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    public Task InvokeProxyPipelineAsync(HttpContext context, RequestDelegate next) =>
        InvokeCurrentPipelineAsync(context, domain => domain.ProxyPipeline, next);

    /// <inheritdoc/>
    public async Task<PluginRuntimeDomainPreparation> PrepareAsync(
        IReadOnlyCollection<string> enabledPluginIds,
        CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
        }

        var enabled = enabledPluginIds
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = _firstPartyPlugins.Values.Select(p => p.Manifest).Concat(_externalHost.Manifests)
            .Where(m => enabled.Contains(m.Id));
        PluginManifestPolicy.Resolve(candidates);
        var plugins = new Dictionary<string, IGatewayPlugin>(StringComparer.OrdinalIgnoreCase);
        var externalLoads = new List<IAsyncDisposable>();
        ServiceProvider? pluginServices = null;

        try
        {
            foreach (var pluginId in enabled)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_firstPartyPlugins.TryGetValue(pluginId, out var firstParty))
                {
                    plugins.Add(pluginId, firstParty);
                    continue;
                }

                try
                {
                    if (!_externalHost.HasManifest(pluginId))
                    {
                        _logger.LogWarning("Plugin '{PluginId}' is enabled but its manifest was not found (may have been removed). Skipping.", pluginId);
                        continue;
                    }

                    var load = _externalHost.LoadRuntime(pluginId);
                    externalLoads.Add(load);
                    plugins.Add(pluginId, load.Plugin);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to load plugin '{PluginId}'. Skipping.", pluginId);
                }
            }

            PluginManifestPolicy.Resolve(plugins.Values.Select(p => p.Manifest));
            var services = new ServiceCollection();
            services.AddSingleton(_rootServices.GetRequiredService<IConfiguration>());
            services.AddSingleton(_rootServices.GetRequiredService<IHostEnvironment>());
            // Forward the root logging factory so plugins can inject ILogger<T> and their log
            // entries flow through the host's Serilog pipeline. ValidateOnBuild below fails
            // otherwise, since plugins like RedisLuaRateLimitStore take ILogger<T> in their ctor.
            services.AddSingleton(_rootServices.GetRequiredService<ILoggerFactory>());
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));

            // YARP selection uses the host policies, including application-defined policies.
            foreach (var policy in _rootServices.GetServices<global::Yarp.ReverseProxy.LoadBalancing.ILoadBalancingPolicy>())
            {
                services.AddSingleton(policy);
            }

            foreach (var plugin in plugins.Values)
            {
                services.AddSingleton<IGatewayPlugin>(plugin);
                plugin.ConfigureServices(services);
            }

            pluginServices = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true
            });
            var servicesWithFallback = new PluginRuntimeServiceProvider(pluginServices, _rootServices);
            var middleware = BuildMiddlewarePipeline(servicesWithFallback, plugins);
            var proxyPipeline = BuildProxyPipeline(servicesWithFallback, plugins);

            var dashboardBuilder = new PluginDashboardBuilder();

            foreach (var plugin in plugins.Values)
            {
                plugin.ConfigureDashboard(dashboardBuilder);
            }

            var candidate = new PluginRuntimeDomain(servicesWithFallback, plugins, middleware, proxyPipeline, externalLoads, dashboardBuilder)
            { RedirectPipeline = BuildRedirectPipeline(servicesWithFallback, plugins), TerminalRoutePipeline = BuildTerminalRoutePipeline(servicesWithFallback, plugins) };
            return new PluginRuntimeDomainPreparation(this, candidate);
        }
        catch
        {
            // Candidate construction owns these resources until a preparation can take them.
            try
            {
                if (pluginServices != null)
                {
                    await pluginServices.DisposeAsync();
                }
            }
            finally
            {
                foreach (var load in externalLoads.AsEnumerable().Reverse())
                {
                    await load.DisposeAsync();
                }
            }

            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<PluginRuntimeTransitionResult> TransitionAsync(
        IReadOnlyCollection<string> enabledPluginIds,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var preparation = await PrepareAsync(enabledPluginIds, cancellationToken);
            var health = await preparation.CheckHealthAsync(cancellationToken);
            if (health.Status == PluginHealthStatus.Unhealthy)
            {
                return new PluginRuntimeTransitionResult(false, health.Message ?? "Plugin runtime health check failed.");
            }

            await preparation.CommitAsync(cancellationToken);
            return new PluginRuntimeTransitionResult(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to transition the plugin runtime domain. The previous domain remains active.");
            return new PluginRuntimeTransitionResult(false, ex.Message);
        }
    }

    /// <summary>
    /// Publishes the prepared generation and starts retirement of the previous generation.
    /// </summary>
    /// <param name="candidate">The prepared generation that becomes active.</param>
    internal Task CommitAsync(PluginRuntimeDomain candidate)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            candidate.Generation = ++_generation;
            // New requests see the candidate immediately. Existing leases keep the old generation alive.
            var previous = Interlocked.Exchange(ref _current, candidate);
            TrackRetirement(previous);
            StartPostTransitionWatch();
        }

        return Task.CompletedTask;
    }

    // Called under the lifecycle gate. Completed successful tasks do not retain old providers.
    /// <summary>
    /// Tracks asynchronous cleanup until the previous generation finishes draining.
    /// </summary>
    /// <param name="domain">The previous generation that must drain before its resources are disposed.</param>
    private void TrackRetirement(PluginRuntimeDomain domain)
    {
        _draining[domain] = DrainClock.GetTimestamp();
        var task = RetirePreviousAsync(domain);
        _retirements.Add(task);
        _ = task.ContinueWith(completed =>
        {
            lock (_lifecycleGate)
            {
                _retirements.Remove(completed);
            }
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        lock (_lifecycleGate)
        {
            if (_shutdownTask != null)
            {
                return new ValueTask(_shutdownTask);
            }

            _stopping = true;
            TrackRetirement(Current);
            _shutdownTask = ShutdownAsync(_retirements.ToArray(), _watchTask);
            return new ValueTask(_shutdownTask);
        }
    }

    /// <summary>
    /// Handles shutdown plugin runtime domain manager.
    /// </summary>
    /// <param name="retirements">The retirements used for plugin runtime domain manager.</param>
    /// <param name="watch">The watch used for plugin runtime domain manager.</param>
    private async Task ShutdownAsync(Task[] retirements, Task watch)
    {
        await Task.Yield();

        try
        {
            await _watchCancellation.CancelAsync();
            await Task.WhenAll(retirements.Append(watch));
        }
        finally
        {
            _watchCancellation.Dispose();
        }
    }

    /// <summary>
    /// Handles retire previous.
    /// </summary>
    /// <param name="previous">The previous used for plugin runtime domain manager.</param>
    private async Task RetirePreviousAsync(PluginRuntimeDomain previous)
    {
        try
        {
            await previous.RetireAndDisposeAsync();
            CompleteDrain(previous, false);
        }
        catch (Exception ex)
        {
            CompleteDrain(previous, true);
            _logger.LogError(ex, "Failed to dispose a retired plugin runtime domain.");
            throw;
        }
    }

    /// <summary>
    /// Watches the proxy pipeline error rate for a short window after a runtime domain transition.
    /// The watch only logs an alert when the error rate spikes; it never rolls back automatically.
    /// </summary>
    private void StartPostTransitionWatch()
    {
        var monitor = _rootServices.GetService<IPluginResourceMonitor>();
        if (monitor == null)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _postTransitionWatchRunning, 1, 0) != 0)
        {
            return;
        }

        var before = TrySnapshot(monitor);
        if (before == null)
        {
            Volatile.Write(ref _postTransitionWatchRunning, 0);
            return;
        }

        _watchTask = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(PostTransitionWatchWindow, _watchCancellation.Token).ConfigureAwait(false);
                var after = TrySnapshot(monitor);
                if (after == null)
                {
                    return;
                }

                var requestDelta = after.TotalRequests - before.TotalRequests;
                var errorDelta = after.TotalErrors - before.TotalErrors;
                if (requestDelta < PostTransitionWatchMinimumRequests || errorDelta <= 0)
                {
                    return;
                }

                var errorRate = (double)errorDelta / requestDelta;
                if (errorRate < PostTransitionWatchErrorRateThreshold)
                {
                    return;
                }

                var offenders = after.PerPlugin
                    .Select(current =>
                    {
                        var priorErrors = before.PerPlugin
                            .Where(p => string.Equals(p.PluginId, current.PluginId, StringComparison.OrdinalIgnoreCase))
                            .Select(p => (long?)p.Errors)
                            .FirstOrDefault();
                        return (current.PluginId, ErrorDelta: current.Errors - (priorErrors ?? 0));
                    })
                    .Where(p => p.ErrorDelta > 0)
                    .OrderByDescending(p => p.ErrorDelta)
                    .Take(3)
                    .Select(p => $"{p.PluginId} (+{p.ErrorDelta})")
                    .ToArray();

                _logger.LogWarning(
                    "Plugin runtime domain transitioned {WindowSeconds}s ago and the proxy pipeline error rate spiked to {ErrorRate:P1} ({ErrorCount} of {RequestCount} requests). Top error sources: {Offenders}. No automatic rollback is performed; verify the recently toggled plugins.",
                    PostTransitionWatchWindow.TotalSeconds, errorRate, errorDelta, requestDelta,
                    offenders.Length > 0 ? string.Join(", ", offenders) : "unknown");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Post-transition plugin pipeline watch aborted.");
            }
            finally
            {
                Volatile.Write(ref _postTransitionWatchRunning, 0);
            }
        });
    }

    /// <summary>
    /// Attempts to snapshot and reports whether it succeeds.
    /// </summary>
    /// <param name="monitor">The monitor used for plugin runtime domain manager.</param>
    private PluginPipelineSnapshot? TrySnapshot(IPluginResourceMonitor monitor)
    {
        try
        {
            var usage = monitor.GetAllUsage();
            long totalRequests = 0;
            long totalErrors = 0;
            var perPlugin = new List<PluginPipelinePluginStats>(usage.Count);

            foreach (var entry in usage)
            {
                totalRequests += entry.RequestCount;
                totalErrors += entry.ErrorCount;
                perPlugin.Add(new(entry.PluginId, entry.RequestCount, entry.ErrorCount));
            }

            return new PluginPipelineSnapshot(totalRequests, totalErrors, perPlugin);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to snapshot plugin request statistics for the post-transition watch.");
            return null;
        }
    }

    /// <summary>
    /// Records the request and error totals for one plugin in the pipeline.
    /// </summary>
    /// <param name="PluginId">The unique ID of the gateway plugin.</param>
    /// <param name="Requests">The requests included in this plugin pipeline plugin stats.</param>
    /// <param name="Errors">The errors included in this plugin pipeline plugin stats.</param>
    private sealed record PluginPipelinePluginStats(string PluginId, long Requests, long Errors);

    /// <summary>
    /// Holds the pipeline delegates built for one plugin generation.
    /// </summary>
    /// <param name="TotalRequests">The total requests included in this plugin pipeline snapshot.</param>
    /// <param name="TotalErrors">The total errors included in this plugin pipeline snapshot.</param>
    /// <param name="PerPlugin">The per plugin included in this plugin pipeline snapshot.</param>
    private sealed record PluginPipelineSnapshot(
        long TotalRequests,
        long TotalErrors,
        IReadOnlyList<PluginPipelinePluginStats> PerPlugin);

    /// <summary>
    /// Handles invoke current pipeline.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="pipelineSelector">The pipeline selector used for plugin runtime domain manager.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    private async Task InvokeCurrentPipelineAsync(
        HttpContext context,
        Func<PluginRuntimeDomain, RequestDelegate> pipelineSelector,
        RequestDelegate next)
    {
        if (context.Items.TryGetValue(RequestDomainKey, out var active) && active is PluginRuntimeDomain requestDomain)
        {
            await InvokePipelineAsync(context, pipelineSelector(requestDomain), next);
            return;
        }

        PluginRuntimeDomain domain;
        PluginRuntimeDomainLease lease;
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            domain = Current;
            if (!domain.TryAcquire(out lease))
            {
                throw new ObjectDisposedException(nameof(PluginRuntimeDomain));
            }
        }

        using (lease)
        {
            context.Items[RequestDomainKey] = domain;

            try
            {
                await InvokePipelineAsync(context, pipelineSelector(domain), next);
            }
            finally
            {
                context.Items.Remove(RequestDomainKey);
            }
        }
    }

    /// <summary>
    /// Handles invoke pipeline.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="pipeline">The next component in the HTTP request pipeline.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    private static async Task InvokePipelineAsync(HttpContext context, RequestDelegate pipeline, RequestDelegate next)
    {
        var hadPrevious = context.Items.TryGetValue(PipelineContinuationKey, out var previous);
        context.Items[PipelineContinuationKey] = next;

        try
        {
            await pipeline(context);
        }
        finally
        {
            if (hadPrevious)
            {
                context.Items[PipelineContinuationKey] = previous;
            }
            else
            {
                context.Items.Remove(PipelineContinuationKey);
            }
        }
    }

    /// <summary>
    /// Builds proxy pipeline from the supplied inputs.
    /// </summary>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="plugins">The plugins used for plugin runtime domain manager.</param>
    private static RequestDelegate BuildProxyPipeline(
        IServiceProvider services,
        Dictionary<string, IGatewayPlugin> plugins)
    {
        var builder = new ReverseProxyApplicationBuilderAdapter(new ApplicationBuilder(services));

        builder.Use(async (context, next) =>
        {
            var started = Stopwatch.GetTimestamp();
            var succeeded = true;

            try
            {
                await next(context);
            }
            catch
            {
                succeeded = false;
                throw;
            }
            finally
            {
                var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                try
                {
                    var monitor = context.RequestServices.GetService<IPluginResourceMonitor>();
                    var pluginManager = context.RequestServices.GetService<IGatewayPluginManager>();
                    if (monitor != null && pluginManager != null)
                    {
                        // A request can finish after its runtime domain retires.
                        var enabledPlugins = (pluginManager as GatewayPluginManager)?.EnabledPlugins;

                        foreach (var plugin in plugins.Values)
                        {
                            var pluginId = plugin.PluginId;
                            if (enabledPlugins?.ContainsKey(pluginId) ?? pluginManager.IsPluginEnabled(pluginId))
                            {
                                monitor.RecordRequest(pluginId, elapsedMs, succeeded);
                            }
                        }
                    }
                }
                catch
                { /* best-effort monitoring */ }
            }
        });

        foreach (var manifest in PluginManifestPolicy.Resolve(plugins.Values.Select(p => p.Manifest)))
        {
            if (plugins.TryGetValue(manifest.Id, out var plugin))
            {
                plugin.ConfigureProxyPipeline(builder);
            }
        }

        builder.Run(ContinueHostPipelineAsync);
        return builder.Build();
    }

    /// <summary>
    /// Builds middleware pipeline from the supplied inputs.
    /// </summary>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="plugins">The plugins used for plugin runtime domain manager.</param>
    private static RequestDelegate BuildMiddlewarePipeline(
        IServiceProvider services,
        Dictionary<string, IGatewayPlugin> plugins)
    {
        var builder = new ApplicationBuilder(services);

        foreach (var manifest in PluginManifestPolicy.Resolve(plugins.Values.Select(p => p.Manifest)))
        {
            plugins[manifest.Id].ConfigureMiddleware(builder);
        }

        builder.Run(ContinueHostPipelineAsync);
        return builder.Build();
    }



    /// <summary>
    /// Handles continue host pipeline.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    private static Task ContinueHostPipelineAsync(HttpContext context) =>
        context.Items.TryGetValue(PipelineContinuationKey, out var continuation) && continuation is RequestDelegate next
            ? next(context)
            : Task.CompletedTask;

    /// <summary>
    /// Exposes a standard application builder as a YARP proxy branch builder.
    /// </summary>
    /// <param name="inner">The application pipeline builder that receives middleware.</param>
    private sealed class ReverseProxyApplicationBuilderAdapter(IApplicationBuilder inner) : IReverseProxyApplicationBuilder
    {
        public IServiceProvider ApplicationServices { get => inner.ApplicationServices; set => inner.ApplicationServices = value; }
        public IFeatureCollection ServerFeatures => inner.ServerFeatures;
        public IDictionary<string, object?> Properties => inner.Properties;

        /// <inheritdoc/>
        public IApplicationBuilder Use(Func<RequestDelegate, RequestDelegate> middleware)
        {
            inner.Use(middleware);
            return this;
        }

        /// <inheritdoc/>
        public IApplicationBuilder New() => new ReverseProxyApplicationBuilderAdapter(inner.New());

        /// <inheritdoc/>
        public RequestDelegate Build() => inner.Build();
    }

    /// <summary>
    /// Resolves dependencies from the plugin provider before falling back to the host provider.
    /// </summary>
    /// <param name="plugin">The service provider used to resolve dependencies.</param>
    /// <param name="root">The service provider used to resolve dependencies.</param>
    private sealed class PluginRuntimeServiceProvider(IServiceProvider plugin, IServiceProvider root) :
        IServiceProvider, IServiceScopeFactory, IServiceProviderIsService, IDisposable, IAsyncDisposable
    {
        /// <inheritdoc/>
        public object? GetService(Type serviceType) => serviceType == typeof(IServiceProviderIsService)
            ? this : plugin.GetService(serviceType) ?? root.GetService(serviceType);

        /// <inheritdoc/>
        public bool IsService(Type serviceType) => serviceType == typeof(IServiceProviderIsService) ||
            plugin.GetRequiredService<IServiceProviderIsService>().IsService(serviceType) ||
            root.GetRequiredService<IServiceProviderIsService>().IsService(serviceType);

        /// <inheritdoc/>
        public IServiceScope CreateScope() => plugin.GetRequiredService<IServiceScopeFactory>().CreateScope();

        /// <inheritdoc/>
        public void Dispose() => (plugin as IDisposable)?.Dispose();

        /// <inheritdoc/>
        public ValueTask DisposeAsync() => plugin is IAsyncDisposable asyncDisposable
            ? asyncDisposable.DisposeAsync()
            : DisposeSynchronously();

        /// <summary>
        /// Releases resources held by synchronously.
        /// </summary>
        private ValueTask DisposeSynchronously()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

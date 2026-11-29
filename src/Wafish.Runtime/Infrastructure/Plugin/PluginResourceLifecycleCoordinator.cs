using Wafish.Plugins;
using Wafish.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Wafish.Dashboard.Infrastructure.Plugin;

/// <summary>
/// Reconciles plugin-owned resources against effective activation. This controls resource loops only;
/// it deliberately does not add or remove registrations from the built service provider.
/// </summary>
public sealed class PluginResourceLifecycleCoordinator : BackgroundService, IPluginResourceLifecycleCoordinator
{
    private readonly IGatewayPluginManager _pluginManager;
    private readonly GatewayPluginExecutionPlanProvider _executionPlans;
    private readonly IPluginRuntimeResource[] _resources;
    private readonly ILogger<PluginResourceLifecycleCoordinator> _logger;
    private int _stopping;
    private readonly SemaphoreSlim _reconcileLock = new(1, 1);
    private volatile IReadOnlyList<PluginRuntimeResourceSnapshot> _snapshots = Array.Empty<PluginRuntimeResourceSnapshot>();

    /// <summary>
    /// Creates an instance of <see cref="PluginResourceLifecycleCoordinator"/> with the supplied inputs.
    /// </summary>
    /// <param name="pluginManager">The plugin manager used for plugin resource lifecycle coordinator.</param>
    /// <param name="executionPlans">The provider of the policy plan pinned to the current request.</param>
    /// <param name="resources">The resources used for plugin resource lifecycle coordinator.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public PluginResourceLifecycleCoordinator(
        IGatewayPluginManager pluginManager,
        GatewayPluginExecutionPlanProvider executionPlans,
        IEnumerable<IPluginRuntimeResource> resources,
        ILogger<PluginResourceLifecycleCoordinator> logger)
    {
        _pluginManager = pluginManager;
        _executionPlans = executionPlans;
        _resources = resources.ToArray();
        _logger = logger;
    }

    /// <inheritdoc/>
    public IReadOnlyList<PluginRuntimeResourceSnapshot> GetRuntimeResources(string pluginId) =>
        _snapshots.Where(resource => resource.ResourceId.StartsWith(pluginId + ":", StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <inheritdoc/>
    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        await _reconcileLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (Volatile.Read(ref _stopping) != 0)
            {
                return;
            }

            var plan = _executionPlans.Current;

            foreach (var resource in _resources)
            {
                try
                {
                    var shouldRun = _pluginManager.IsPluginEnabled(resource.PluginId) && HasEnabledBinding(resource.PluginId, plan);
                    var current = await resource.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
                    if (shouldRun && !current.Running)
                    {
                        try
                        {
                            await resource.StartResourceAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch
                        {
                            // A partially started resource still owns its acquired handles.
                            try
                            {
                                await resource.StopResourceAsync(CancellationToken.None).ConfigureAwait(false);
                            }
                            catch (Exception cleanup)
                            {
                                _logger.LogError(cleanup, "Partial startup cleanup failed for {ResourceId}", resource.ResourceId);
                            }

                            throw;
                        }
                    }
                    else if (!shouldRun && current.Health != PluginResourceHealthStatus.Stopped)
                    {
                        await resource.StopResourceAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Failed to reconcile runtime resource {ResourceId}", resource.ResourceId);
                }
            }

            await RefreshSnapshotsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

    /// <summary>
    /// Runs the pending plugin resource lifecycle coordinator work and reports the result.
    /// </summary>
    /// <param name="stoppingToken">A token that cancels the operation.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Stops plugin resource lifecycle coordinator and waits for its work to finish.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the shutdown.</param>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _stopping, 1);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await _reconcileLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            foreach (var resource in _resources.Reverse())
            {
                try
                {
                    await resource.StopResourceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Failed to stop runtime resource {ResourceId}", resource.ResourceId);
                }
            }

            await RefreshSnapshotsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

    /// <summary>
    /// Refreshes snapshots from its source.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    private async Task RefreshSnapshotsAsync(CancellationToken cancellationToken)
    {
        var snapshots = new List<PluginRuntimeResourceSnapshot>(_resources.Length);

        foreach (var resource in _resources)
        {
            try
            {
                snapshots.Add(await resource.CheckHealthAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Failed to check runtime resource {ResourceId}", resource.ResourceId);
                snapshots.Add(new PluginRuntimeResourceSnapshot(
                    resource.ResourceId,
                    resource.ResourceType,
                    false,
                    PluginResourceHealthStatus.Faulted,
                    null,
                    DateTimeOffset.UtcNow,
                    "Resource health check failed. See host logs.",
                    new Dictionary<string, long>()));
            }
        }

        _snapshots = snapshots;
    }

    /// <summary>
    /// Checks for the presence of enabled binding.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="plan">The plan used for plugin resource lifecycle coordinator.</param>
    private static bool HasEnabledBinding(string pluginId, GatewayPluginExecutionPlan plan) => pluginId switch
    {
        "proxy-log" => plan.ProxyLogByRoute.Count > 0,
        "circuit-breaker" => plan.CircuitBreakerByCluster.Count > 0,
        "service-discovery" => plan.ServiceDiscoveryByCluster.Values.Any(config => config.Enabled),
        _ => false
    };
}

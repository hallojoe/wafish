using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wafish.Infrastructure.Middleware;
using Wafish.Plugins;
using Wafish.Infrastructure.State;
using Wafish.Infrastructure.Resilience;
using Yarp.ReverseProxy.Model;
using Wafish.Services;

namespace Wafish.Plugin.CircuitBreaker;

/// <summary>
/// Per-destination circuit breaker middleware.
/// Reads configuration from cluster-level CircuitBreakerConfig.
/// Tracks rolling failure ratios and owns selected destination probes.
/// States: Closed → Open → HalfOpen → Closed.
/// 
/// Circuit state is managed via <see cref="ICircuitStateStore"/> (Singleton),
/// shared with controllers, warmup services, and retry middleware.
/// </summary>
public sealed class CircuitBreakerMiddleware : GatewayMiddlewareBase
{

    private long _lastCleanup = Environment.TickCount64;
    private readonly GatewayPluginExecutionPlanProvider _executionPlans;
    private readonly ICircuitStateStore _circuitStore;
    private readonly IDestinationCandidateCoordinator _destinationCoordinator;


    /// <summary>
    /// Creates an instance of <see cref="CircuitBreakerMiddleware"/> with the supplied inputs.
    /// </summary>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="dashOptions">The options that supply settings for circuit breaker.</param>
    /// <param name="pluginManager">The plugin manager used for circuit breaker.</param>
    /// <param name="yarpConfig">The YARP config used for circuit breaker.</param>
    /// <param name="circuitStore">The circuit store used for circuit breaker.</param>
    /// <param name="executionPlans">The provider of the policy plan pinned to the current request.</param>
    /// <param name="destinationCoordinator">The destination coordinator used for circuit breaker.</param>
    public CircuitBreakerMiddleware(
        RequestDelegate next,
        ILogger<CircuitBreakerMiddleware> logger,
        IOptions<GatewayMiddlewareOptions> dashOptions,
        IGatewayPluginManager pluginManager,
        IDynamicYarpConfigService yarpConfig,
        ICircuitStateStore circuitStore,
        GatewayPluginExecutionPlanProvider executionPlans,
        IDestinationCandidateCoordinator destinationCoordinator)
        : base(next, dashOptions, pluginManager, yarpConfig)
    {
        _executionPlans = executionPlans;
        _circuitStore = circuitStore;
        _destinationCoordinator = destinationCoordinator;
    }

    /// <summary>
    /// Applies circuit breaker rules to the current request and continues the pipeline when allowed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        var feature = context.Features.Get<IReverseProxyFeature>();
        var clusterId = feature?.Cluster.Config.ClusterId;
        if (IsDashboardRequest(context) || clusterId == null ||
            !_executionPlans.Current.CircuitBreakerByCluster.TryGetValue(clusterId, out var config) || !config.Enabled)
        {
            await Next(context);
            return;
        }

        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastCleanup);
        if (now - last > 10_800_000 && Interlocked.CompareExchange(ref _lastCleanup, now, last) == last)
        {
            _circuitStore.CleanupStale(TimeSpan.FromHours(3));
        }

        var destination = feature!.AvailableDestinations.Count == 1 ? feature.AvailableDestinations[0] : null;
        using var attempt = destination == null ? null : _circuitStore.TryAcquireAttempt(clusterId, destination.DestinationId, config);
        var maintenance = context.RequestServices?.GetService<IDestinationMaintenanceStore>();
        if (attempt == null || maintenance?.AllowsTraffic(clusterId, destination!.DestinationId, attempt.IsRecoveryProbe) == false)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        try
        {
            await Next(context);
            if (!context.RequestAborted.IsCancellationRequested)
            {
                attempt.Complete(config.FailureStatusCodes.Contains(context.Response.StatusCode) || context.Response.StatusCode >= 500);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            attempt.Complete(true);
            throw;
        }
        finally
        {
            _destinationCoordinator.MarkAttempted(context, feature.ProxiedDestination);
        }
    }
}

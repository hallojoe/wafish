using Microsoft.AspNetCore.Http;
using Wafish.Infrastructure.State;
using Wafish.Services;
using Yarp.ReverseProxy.Model;

namespace Wafish.Dashboard.Infrastructure.Resilience;

/// <summary>
/// Applies the destination maintenance policy while processing gateway requests.
/// </summary>
/// <param name="next">The next component in the HTTP request pipeline.</param>
/// <param name="maintenance">The store that maintains i destination maintenance data.</param>
/// <param name="circuits">The store that maintains i circuit state data.</param>
/// <param name="plans">The provider of the policy plan pinned to the current request.</param>
internal sealed class DestinationMaintenanceMiddleware(RequestDelegate next, IDestinationMaintenanceStore maintenance,
    ICircuitStateStore circuits, GatewayPluginExecutionPlanProvider plans)
{
    /// <summary>
    /// Applies destination maintenance rules to the current request and continues the pipeline when allowed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        var feature = context.Features.Get<IReverseProxyFeature>();
        if (feature is not null)
        {
            var clusterId = feature.Cluster.Config.ClusterId;
            var probesEnabled = plans.Current.CircuitBreakerByCluster.TryGetValue(clusterId, out var config) && config.Enabled;
            feature.AvailableDestinations = feature.AvailableDestinations.Where(d => maintenance.AllowsTraffic(clusterId, d.DestinationId,
                probesEnabled && circuits is ICircuitRecoveryState recovery && recovery.IsRecoveryProbeEligible(clusterId, d.DestinationId))).ToArray();
            if (feature.AvailableDestinations.Count == 0)
            {
                context.Response.StatusCode = 503;
                return;
            }
        }
        await next(context);
    }
}

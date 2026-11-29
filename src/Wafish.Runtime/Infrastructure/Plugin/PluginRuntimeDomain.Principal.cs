using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugin.ClaimsTransform;
using Wafish.Runtime;
using Wafish.Services;
using Yarp.ReverseProxy.Model;

namespace Wafish.Dashboard.Infrastructure.Plugin;

public sealed partial class PluginRuntimeDomainManager
{
    /// <summary>
    /// Handles invoke principal pipeline.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    internal async Task InvokePrincipalPipelineAsync(HttpContext context, RequestDelegate next)
    {
        if (!PrincipalClaimTransformer.RequiresTransformation(context))
        {
            await next(context);
            return;
        }
        try
        {
            context.RequestServices.GetRequiredService<RoutePolicyPipelineSupport>().RequirePrincipalTransformation();
        }
        catch (ArgumentException)
        {
            context.Response.StatusCode = 503;
            return;
        }

        if (context.RequestServices.GetRequiredService<IPolicyEvaluator>() is not PrincipalPolicyEvaluator)
        {
            context.Response.StatusCode = 503;
            return;
        }

        var snapshots = context.RequestServices.GetRequiredService<IGatewaySnapshotPublisher>();
        var gate = GatewayPublicationCoordinator.For(snapshots).Gate;
        if (!await gate.WaitAsync(0, context.RequestAborted))
        {
            context.Response.StatusCode = 503;
            return;
        }

        PluginRuntimeDomainLease? lease = null;
        GatewaySnapshot? snapshot = null;

        try
        {
            snapshot = snapshots.Current;
            var route = context.GetEndpoint()!.Metadata.GetMetadata<RouteModel>()!.Config;
            var expected = snapshot.Routes.FirstOrDefault(r => r.RouteId == route.RouteId);
            if (expected == null || !(route with { Order = route.Order ?? int.MaxValue }).Equals(expected with { Order = expected.Order ?? int.MaxValue }))
            {
                context.Response.StatusCode = 503;
                return;
            }
            lease = AcquireInternalLease(context, out var domain);
            context.Items[RequestDomainKey] = domain;
        }
        catch (InternalRouteException)
        {
            context.Response.StatusCode = 503;
            return;
        }
        finally
        {
            gate.Release();
        }

        using (lease)
        using (RequestExecutionSnapshot.Enter(snapshot!))
        {
            try
            {
                await next(context);
            }
            finally
            {
                context.Items.Remove(RequestDomainKey);
            }
        }
    }
}

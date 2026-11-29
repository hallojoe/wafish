using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Dashboard.Infrastructure.Yarp;
using Wafish.Plugin.Aggregation;
using Wafish.Plugin.Media;
using Wafish.Plugins;
using Wafish.Services;
using Yarp.ReverseProxy.Model;

namespace Wafish.Dashboard.Infrastructure.Plugin;

public sealed partial class PluginRuntimeDomainManager
{
    private static readonly object TerminalConfigKey = new();

    /// <summary>
    /// Invokes the terminal handler for the matched media or aggregation route.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    internal Task InvokeTerminalRoutePipelineAsync(HttpContext context, RequestDelegate next) =>
        InvokeCurrentPipelineAsync(context, domain => domain.TerminalRoutePipeline, next);

    /// <summary>
    /// Applies route policies before a media or aggregation handler writes a response.
    /// </summary>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="plugins">The plugins used for plugin runtime domain manager.</param>
    private static RequestDelegate BuildTerminalRoutePipeline(IServiceProvider services, Dictionary<string, IGatewayPlugin> plugins)
    {
        if (!plugins.ContainsKey("request-aggregation") && !plugins.ContainsKey("media"))
        {
            return ContinueHostPipelineAsync;
        }

        var builder = new ReverseProxyApplicationBuilderAdapter(new ApplicationBuilder(services));
        var snapshots = services.GetRequiredService<IGatewaySnapshotPublisher>();
        builder.Use(async (context, next) =>
        {
            var routeId = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config.RouteId;
            var snapshot = RequestExecutionSnapshot.Current ?? snapshots.Current;
            if (routeId == null || !snapshot.TryGetRouteExecutionPlan(routeId, out var plan) ||
                plan!.Plugins.FirstOrDefault(p => p.RuntimeConfig is CompiledAggregation or MediaRoute) is not { } terminal)
            {
                await ContinueHostPipelineAsync(context);
                return;
            }
            if (!plugins.ContainsKey(terminal.Binding.PluginId))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            context.Items[TerminalConfigKey] = terminal.RuntimeConfig;

            try
            {
                await next(context);
            }
            finally
            {
                context.Items.Remove(TerminalConfigKey);
            }
        });
        builder.UseMiddleware<BuiltinTransformMiddleware>();

        foreach (var id in new[] { "proxy-log", "traffic-metrics", "rate-limit", "rate-limit-redis" })
        {
            if (plugins.TryGetValue(id, out var policy))
            {
                policy.ConfigureProxyPipeline(builder);
            }
        }

        builder.Run(context => context.Items[TerminalConfigKey] is MediaRoute media
            ? MediaDelivery.ServeAsync(context, media, services.GetRequiredService<MediaCatalog>(), services.GetRequiredService<TimeProvider>())
            : services.GetRequiredService<AggregationHandler>().InvokeAsync(context, (CompiledAggregation)context.Items[TerminalConfigKey]!));
        return builder.Build();
    }
}

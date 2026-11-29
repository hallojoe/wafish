using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wafish.Plugins;
using Wafish.Services;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Plugin.Media;

/// <summary>
/// Registers media routes independently of the installed storage providers.
/// </summary>
public static class MediaRegistration
{
    /// <summary>
    /// Register the media plugin and source catalog.
    /// </summary>
    /// <param name="services">The gateway service collection.</param>
    public static IServiceCollection AddWafishMedia(this IServiceCollection services)
    {
        services.TryAddSingleton<MediaCatalog>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGatewayPlugin, MediaPlugin>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRoutePluginCompiler, MediaCompiler>());
        return services;
    }
}

/// <summary>
/// Supplies the console schema for a media route.
/// </summary>
internal sealed class MediaPlugin : IGatewayPlugin
{
    public string PluginId => "media";
    public string DisplayName => "Media delivery";
    public string Version => "1.0";
    public PluginManifest Manifest => new(PluginId, DisplayName, Version, [PluginScope.Route],
        [PluginCapability.RequestMiddleware], 60, new(RequestMiddleware: true),
        [new(1, "builtin://plugins/media/schemas/config-v1.json", """
        {"type":"object","additionalProperties":false,"required":["source"],"properties":{
          "source":{"type":"string","title":"Source","minLength":1,"maxLength":64},
          "delivery":{"type":"string","title":"Delivery","enum":["stream","redirect"],"default":"stream"}
        }}
        """)], "Serve objects from a named media source.")
    { RequiredHostCapabilities = [new("wafish.media")] };

    /// <inheritdoc/>
    public void ConfigureServices(IServiceCollection services, object? pluginOptions = null)
    {
    }
    /// <inheritdoc/>
    public void ConfigureMiddleware(IApplicationBuilder app)
    {
    }
    /// <inheritdoc/>
    public void ConfigureProxyPipeline(IReverseProxyApplicationBuilder proxyPipeline)
    {
    }
}

/// <summary>
/// Pins the source and object-key parameter for one route generation.
/// </summary>
internal sealed record MediaRoute(MediaSource Source, string Parameter, bool Redirect, bool Pinned);

/// <summary>
/// Defines the saved source name and delivery mode.
/// </summary>
internal sealed record MediaBinding(string Source, string Delivery = "stream");

/// <summary>
/// Validates media bindings before configuration activation.
/// </summary>
internal sealed class MediaCompiler(MediaCatalog catalog, RoutePolicyPipelineSupport? support = null) : IRoutePluginCompiler, IGatewaySnapshotValidator
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    /// <inheritdoc/>
    public bool CanCompile(string pluginId) => pluginId.Equals("media", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public CompiledRoutePlugin Compile(PluginBindingSnapshot binding, RouteConfig route)
    {
        support?.RequireEnabled();
        var config = JsonSerializer.Deserialize<MediaBinding>(binding.ConfigJson, Json);
        var pattern = RoutePatternFactory.Parse(route.Match.Path ?? "");
        var parameter = pattern.Parameters.SingleOrDefault(p => p.IsCatchAll);
        if (binding.SchemaVersion != 1 || config == null || !MediaCatalog.ValidName(config.Source) ||
            config.Delivery is not ("stream" or "redirect") || parameter == null || route.ClusterId is { Length: > 0 } ||
            route.Match.Methods?.Any(m => !m.Equals("GET", StringComparison.OrdinalIgnoreCase) && !m.Equals("HEAD", StringComparison.OrdinalIgnoreCase)) == true)
        {
            throw new ArgumentException("Media requires a clusterless catch-all route, a named source, and read-only delivery.");
        }

        var media = new MediaRoute(catalog.Resolve(config.Source), parameter.Name, config.Delivery == "redirect", catalog.IsStaging);
        var metadata = new Dictionary<string, string>(route.Metadata ?? new Dictionary<string, string>()) { ["wafish:media"] = "1" };
        return new(binding, PluginExecutionStage.PreProxy, media, route with { Metadata = metadata });
    }

    /// <inheritdoc/>
    public void Validate(GatewaySnapshot snapshot)
    {
        foreach (var plan in snapshot.RouteExecutionPlans.Values)
        {
            if (plan.Plugins.Any(p => CanCompile(p.Binding.PluginId)) && plan.Plugins.Any(p =>
                p.Binding.PluginId.Equals("redirect", StringComparison.OrdinalIgnoreCase) ||
                p.Binding.PluginId.Equals("request-aggregation", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Media routes can have only one terminal handler.");
            }
        }
    }
}

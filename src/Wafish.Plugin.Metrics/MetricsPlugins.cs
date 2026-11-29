using Wafish.Plugins;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wafish.Plugin.Metrics;

/// <summary>
/// Registers the services and pipeline hooks for the traffic metrics plugin.
/// </summary>
public sealed class TrafficMetricsPlugin : IGatewayPlugin
{
    public string PluginId => "traffic-metrics";
    public string DisplayName => "Traffic Metrics";
    public string Version => "1.0";
    public PluginManifest Manifest => new(PluginId, DisplayName, Version, [PluginScope.Route], [PluginCapability.ProxyPipeline, PluginCapability.Dashboard], 600,
        new PluginResourceRequirements(RequestMiddleware: true),
        [new PluginSchemaReference(1, "builtin://plugins/traffic-metrics/schemas/config-v1.json", """
        {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","additionalProperties":false,"properties":{"enabled":{"type":"boolean","default":true},"includeRequestBytes":{"type":"boolean","default":true},"includeResponseBytes":{"type":"boolean","default":true}}}
        """)], "Route-scoped request, error, latency, and byte metrics.");

    /// <inheritdoc/>
    public void ConfigureServices(IServiceCollection services, object? pluginOptions = null)
    {
    }

    /// <inheritdoc/>
    public void ConfigureMiddleware(IApplicationBuilder app)
    {
    }

    /// <inheritdoc/>
    public void ConfigureProxyPipeline(IReverseProxyApplicationBuilder proxyPipeline) => ConfigureMetricsPipeline(proxyPipeline);

    /// <summary>
    /// Configures metrics pipeline for the host.
    /// </summary>
    /// <param name="pipeline">The builder for the YARP reverse proxy pipeline.</param>
    internal static void ConfigureMetricsPipeline(IReverseProxyApplicationBuilder pipeline)
    {
        const string key = "Wafish.Metrics.Pipeline";
        if (pipeline.Properties.ContainsKey(key))
        {
            return;
        }

        pipeline.Properties[key] = true;
        pipeline.UseMiddleware<PluginMetricsMiddleware>();
    }

    /// <inheritdoc/>
    public void ConfigureDashboard(IPluginDashboardBuilder builder)
    {
    }
}

/// <summary>
/// Registers the services and pipeline hooks for the cluster metrics plugin.
/// </summary>
public sealed class ClusterMetricsPlugin : IGatewayPlugin
{
    public string PluginId => "cluster-metrics";
    public string DisplayName => "Cluster Metrics";
    public string Version => "1.0";
    public PluginManifest Manifest => new(PluginId, DisplayName, Version, [PluginScope.Cluster], [PluginCapability.ProxyPipeline, PluginCapability.Dashboard], 610,
        new PluginResourceRequirements(RequestMiddleware: true),
        [new PluginSchemaReference(1, "builtin://plugins/cluster-metrics/schemas/config-v1.json", """
        {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","additionalProperties":false,"properties":{"enabled":{"type":"boolean","default":true},"includeDestination":{"type":"boolean","default":true}}}
        """)], "Cluster-scoped request, error, latency, and destination metrics.");

    /// <inheritdoc/>
    public void ConfigureServices(IServiceCollection services, object? pluginOptions = null)
    {
    }

    /// <inheritdoc/>
    public void ConfigureMiddleware(IApplicationBuilder app)
    {
    }

    /// <inheritdoc/>
    public void ConfigureProxyPipeline(IReverseProxyApplicationBuilder proxyPipeline) => TrafficMetricsPlugin.ConfigureMetricsPipeline(proxyPipeline);

    /// <inheritdoc/>
    public void ConfigureDashboard(IPluginDashboardBuilder builder)
    {
    }
}

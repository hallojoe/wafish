using Wafish.Plugins;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wafish.Plugin.ServiceDiscovery;

/// <summary>
/// Registers the services and pipeline hooks for the HTTP service discovery plugin.
/// </summary>
public sealed class HttpServiceDiscoveryPlugin : IGatewayPlugin
{
    public string PluginId => "service-discovery";
    public string DisplayName => "Service Discovery";
    public string Version => "1.0";
    public PluginManifest Manifest => new(PluginId, DisplayName, Version, [PluginScope.Cluster], [PluginCapability.BackgroundService, PluginCapability.Dashboard], 50,
        new PluginResourceRequirements(BackgroundServices: true, NetworkConnections: true),
        [new PluginSchemaReference(1, "builtin://plugins/service-discovery/schemas/config-v1.json", """
        {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","additionalProperties":false,"required":["enabled","mode"],"properties":{"enabled":{"type":"boolean","default":true},"mode":{"type":"string","enum":["Static","HttpJson","Consul","Nacos","Eureka","Kubernetes","KubernetesEndpointSlice"],"default":"Static"},"staticEndpoints":{"type":"array","items":{"type":"string","format":"uri"},"uniqueItems":true,"default":[]},"endpoint":{"type":"string","format":"uri"},"serviceName":{"type":"string","minLength":1},"namespace":{"type":"string","default":"default"},"portName":{"type":"string","minLength":1,"maxLength":63},"useServiceAccountToken":{"type":"boolean","default":false},"scheme":{"type":"string","enum":["http","https"],"default":"http"},"refreshSeconds":{"type":"integer","minimum":5,"maximum":3600,"default":30},"requestTimeoutSeconds":{"type":"integer","minimum":1,"maximum":60,"default":5},"maxStaleSeconds":{"type":"integer","minimum":0,"maximum":604800,"default":0,"description":"Maximum elapsed seconds since successful discovery. Zero disables expiry."},"stalePolicy":{"type":"string","enum":["RetainLastKnown","RejectNewTraffic"],"default":"RetainLastKnown","description":"Retain destinations or remove them from the runtime snapshot after maxStaleSeconds."}}}
        """)], "Cluster-scoped static or HTTP JSON endpoint discovery; no network connection is opened unless a cluster binding exists.");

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

    /// <inheritdoc/>
    public void ConfigureDashboard(IPluginDashboardBuilder builder)
    {
    }
}

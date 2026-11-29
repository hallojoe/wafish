using Wafish.Plugins;
using Wafish.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Wafish.Infrastructure.Middleware;

/// <summary>
/// Base class for gateway middleware that share common patterns:
/// dashboard path skip detection, plugin enable check, and cluster UID resolution.
/// </summary>
public abstract class GatewayMiddlewareBase
{
    protected readonly RequestDelegate Next;
    protected string DashPrefix { get; set; }

    private readonly string[] _additionalAdministrationPrefixes;

    private readonly IGatewayPluginManager? _pluginManager;
    private readonly IDynamicYarpConfigService? _yarpConfig;

    /// <summary>
    /// Creates an instance of <see cref="GatewayMiddlewareBase"/> with the supplied inputs.
    /// </summary>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    /// <param name="dashOptions">The options that supply settings for gateway middleware base.</param>
    /// <param name="pluginManager">The optional plugin manager for this operation.</param>
    /// <param name="yarpConfig">The optional YARP config for this operation.</param>
    protected GatewayMiddlewareBase(
        RequestDelegate next,
        IOptions<GatewayMiddlewareOptions> dashOptions,
        IGatewayPluginManager? pluginManager = null,
        IDynamicYarpConfigService? yarpConfig = null)
    {
        Next = next;
        DashPrefix = "/" + dashOptions.Value.RoutePrefix.Trim('/');
        _additionalAdministrationPrefixes = dashOptions.Value.AdditionalAdministrationPrefixes
            .Select(prefix => "/" + prefix.Trim('/')).ToArray();
        _pluginManager = pluginManager;
        _yarpConfig = yarpConfig;
    }

    /// <summary>
    /// Returns <c>true</c> if the request targets the Dashboard UI or its static content.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    protected bool IsDashboardRequest(HttpContext context)
    {
        var path = context.Request.Path;
        return path.StartsWithSegments(DashPrefix, StringComparison.OrdinalIgnoreCase) ||
               _additionalAdministrationPrefixes.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns <c>true</c> if the named plugin is currently enabled.
    /// Returns <c>true</c> when no plugin manager was provided (pass-through).
    /// </summary>
    /// <param name="pluginName">The plugin name used for gateway middleware base.</param>
    protected bool IsPluginEnabled(string pluginName)
        => _pluginManager?.IsPluginEnabled(pluginName) ?? true;

    /// <summary>
    /// Resolves the stable cluster UID from the dynamic YARP configuration.
    /// Returns <c>null</c> when no config service was provided or the cluster is not found.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    protected string? ResolveClusterUid(string clusterId)
        => _yarpConfig?.GetDynamicConfig()?.Clusters.FirstOrDefault(c =>
            string.Equals(c.Config.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase))
            ?.ClusterUid;
}

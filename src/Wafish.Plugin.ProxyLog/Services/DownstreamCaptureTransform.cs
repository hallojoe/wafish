using Wafish.Plugins;
using Wafish.Services;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace Wafish.Plugin.ProxyLog.Services;

/// <summary>
/// Captures downstream request metadata after all configured YARP transforms.
/// Request body logging reuses the already buffered upstream body to avoid a second full copy.
/// </summary>
internal sealed class DownstreamCaptureTransform : RequestTransform
{
    /// <summary>
    /// Applies downstream capture transform to the current operation.
    /// </summary>
    /// <param name="context">The context used for downstream capture transform.</param>
    public override ValueTask ApplyAsync(RequestTransformContext context)
    {
        var request = context.ProxyRequest;
        context.HttpContext.Items["DownstreamMethod"] = request.Method.Method;
        context.HttpContext.Items["DownstreamUrl"] = request.RequestUri?.ToString();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Registers DownstreamCaptureTransform for all YARP routes.
/// </summary>
public sealed class DownstreamCaptureTransformProvider : ITransformProvider
{
    private readonly GatewayPluginExecutionPlanProvider _executionPlans;
    private readonly ProxyLogRuntimeSettings _runtimeSettings;

    /// <summary>
    /// Creates an instance of <see cref="DownstreamCaptureTransformProvider"/> with the supplied inputs.
    /// </summary>
    /// <param name="executionPlans">The provider of the policy plan pinned to the current request.</param>
    /// <param name="runtimeSettings">The runtime settings used for downstream capture transform provider.</param>
    public DownstreamCaptureTransformProvider(
        GatewayPluginExecutionPlanProvider executionPlans,
        ProxyLogRuntimeSettings runtimeSettings)
    {
        _executionPlans = executionPlans;
        _runtimeSettings = runtimeSettings;
    }

    /// <inheritdoc/>
    public void Apply(TransformBuilderContext context)
    {
        if (!RouteProxyLogSettingsResolver.TryResolve(
                _executionPlans.Current,
                context.Route.RouteId,
                _runtimeSettings.Current,
                out var settings) ||
            !settings.RequestBodyCaptureEnabled)
        {
            return;
        }

        // Add at the END so metadata reflects the final transformed request.
        context.RequestTransforms?.Add(new DownstreamCaptureTransform());
    }

    /// <inheritdoc/>
    public void ValidateRoute(TransformRouteValidationContext context)
    {
    }

    /// <inheritdoc/>
    public void ValidateCluster(TransformClusterValidationContext context)
    {
    }
}

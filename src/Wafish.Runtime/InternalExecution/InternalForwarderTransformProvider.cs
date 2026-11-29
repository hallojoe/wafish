using Microsoft.AspNetCore.Http;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace Wafish.Runtime.InternalExecution;

/// <summary>
/// Supplies internal forwarder transform data to callers.
/// </summary>
internal sealed class InternalForwarderTransformProvider : ITransformProvider
{
    /// <inheritdoc/>
    public void ValidateRoute(TransformRouteValidationContext context)
    {
    }

    /// <inheritdoc/>
    public void ValidateCluster(TransformClusterValidationContext context)
    {
    }

    /// <inheritdoc/>
    public void Apply(TransformBuilderContext context) => context.AddRequestTransform(request =>
    {
        if (request.HttpContext.Features.Get<InternalRouteExecutor.PinnedProxyFeature>() != null)
        {
            request.HttpContext.Features.Set<IForwarderErrorFeature>(null);
        }

        return ValueTask.CompletedTask;
    });
}

using Yarp.ReverseProxy.Transforms.Builder;

namespace Wafish.Plugin.RouteAuthorization;

/// <summary>
/// Prepares immutable authorization policies while YARP builds endpoints.
/// </summary>
public sealed class RouteAuthorizationTransformProvider : ITransformProvider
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
    public void Apply(TransformBuilderContext context)
    {
        if (context.Route.Metadata?.ContainsKey(RouteAuthorizationCompiler.MetadataKey) == true)
        {
            _ = RouteAuthorizationMiddleware.Prepare(context.Route);
        }
    }
}

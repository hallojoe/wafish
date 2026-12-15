using Wafish.Services;
using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Ingress.Adapter;

/// <summary>Optional decorator that rejects ownership conflicts before Wafish configuration publication.</summary>
/// <remarks>Register as the sole snapshot compiler when native direct host ownership is enabled.</remarks>
public sealed class NativeIngressOwnershipCompiler(IGatewaySnapshotCompiler inner, NativeIngressOwnership ownership) : IGatewaySnapshotCompiler
{
    public async Task<GatewaySnapshot> CompileAsync(
        IReadOnlyList<RouteConfig> routes,
        IReadOnlyList<ClusterConfig> clusters,
        long version,
        CancellationToken ct = default,
        IReadOnlyList<PluginBindingEntity>? candidateBindings = null,
        IReadOnlyDictionary<string, string>? candidateRouteIds = null,
        IReadOnlyDictionary<string, string>? candidateClusterIds = null)
    {
        ownership.ValidateGatewayRoutes(routes);
        var snapshot = await inner.CompileAsync(routes, clusters, version, ct, candidateBindings, candidateRouteIds, candidateClusterIds);
        ownership.ValidateGatewayRoutes(snapshot.Routes);
        return snapshot;
    }
}

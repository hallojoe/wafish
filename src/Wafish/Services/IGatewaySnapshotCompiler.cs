using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Provides the global activation state used when compiling plugin bindings.
/// </summary>
public interface IPluginActivationState
{
    /// <summary>
    /// Returns whether bindings for the specified plugin may enter a gateway snapshot.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    bool IsPluginEnabled(string pluginId);
}

/// <summary>
/// Default activation state used when no plugin host supplies global lifecycle state.
/// </summary>
public sealed class AllowAllPluginActivationState : IPluginActivationState
{
    /// <inheritdoc/>
    public bool IsPluginEnabled(string pluginId) => !string.IsNullOrWhiteSpace(pluginId);
}

/// <summary>
/// Compiles persisted plugin bindings with an immutable YARP configuration.
/// </summary>
public interface IGatewaySnapshotCompiler
{
    /// <summary>
    /// Validates the route, cluster, and binding configuration and builds the next immutable snapshot.
    /// </summary>
    /// <param name="routes">The route configuration to include in the new snapshot.</param>
    /// <param name="clusters">The cluster configuration to include in the new snapshot.</param>
    /// <param name="version">The nonnegative version assigned to the new snapshot.</param>
    /// <param name="ct">A token that cancels snapshot compilation.</param>
    /// <param name="candidateBindings">The draft bindings to validate instead of reading the persisted bindings.</param>
    /// <param name="candidateRouteIds">The draft route IDs indexed by stable route UID.</param>
    /// <param name="candidateClusterIds">The draft cluster IDs indexed by stable cluster UID.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068", Justification = "Preserve the public parameter order for existing positional callers.")]
    Task<GatewaySnapshot> CompileAsync(
        IReadOnlyList<RouteConfig> routes,
        IReadOnlyList<ClusterConfig> clusters,
        long version,
        CancellationToken ct = default,
        IReadOnlyList<PluginBindingEntity>? candidateBindings = null,
        IReadOnlyDictionary<string, string>? candidateRouteIds = null,
        IReadOnlyDictionary<string, string>? candidateClusterIds = null);
}

/// <summary>
/// Atomically publishes compiled gateway snapshots.
/// </summary>
public interface IGatewaySnapshotPublisher
{
    GatewaySnapshot Current { get; }

    /// <summary>
    /// Publishes and returns the supplied snapshot when its version is newer than the active version.
    /// </summary>
    /// <param name="snapshot">The compiled routes, clusters, and policies to use for this operation.</param>
    GatewaySnapshot Publish(GatewaySnapshot snapshot);
}

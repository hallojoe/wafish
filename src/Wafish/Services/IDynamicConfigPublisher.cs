using Wafish.Models;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Builds an immutable snapshot from the mutable <see cref="GatewayDynamicConfig"/> working set
/// and pushes it to the <see cref="WafishProxyConfigProvider"/> for YARP hot-reload.
/// </summary>
internal interface IDynamicConfigPublisher
{
    /// <summary>
    /// Publish the given config as a snapshot to the proxy provider. Merge policy metadata into
    /// route metadata and normalize transforms (YARP-facing copy only).
    /// </summary>
    /// <param name="config">The route and cluster state used for this configuration operation.</param>
    /// <param name="version">The revision to read, validate, or assign.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<Action> PrepareAsync(GatewayDynamicConfig config, long version, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes dynamic config publisher available to consumers.
    /// </summary>
    /// <param name="config">The route and cluster state used for this configuration operation.</param>
    /// <param name="version">The revision to read, validate, or assign.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task PublishAsync(GatewayDynamicConfig config, long version, CancellationToken cancellationToken = default);

    /// <summary>
    /// Remove destinations with empty/null addresses from a single cluster, preserving every other
    /// native field via <c>with</c>.
    /// </summary>
    /// <param name="cluster">The YARP cluster configuration used for this operation.</param>
    ClusterConfig SanitizeCluster(ClusterConfig cluster);
}

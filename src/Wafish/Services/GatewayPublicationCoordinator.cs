using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// One preparation/commit gate per publisher. Hold it until activation completes.
/// </summary>
public sealed class GatewayPublicationCoordinator
{
    private static readonly ConditionalWeakTable<IGatewaySnapshotPublisher, GatewayPublicationCoordinator> Coordinators = new();
    private readonly Dictionary<string, (PluginBindingSnapshot Binding, IReadOnlyDictionary<string, DestinationConfig> Destinations)> _discoveries = new(StringComparer.Ordinal);
    public long? ActiveBindingRevision { get; set; }
    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>
    /// Gets the coordinator shared by operations that publish through the same snapshot publisher.
    /// </summary>
    /// <param name="publisher">The publisher whose configuration writes share a gate.</param>
    public static GatewayPublicationCoordinator For(IGatewaySnapshotPublisher publisher) => Coordinators.GetValue(publisher, _ => new());

    /// <summary>
    /// Remembers the discovered destinations and the binding that produced them.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="binding">The plugin configuration and target resolved for the snapshot.</param>
    /// <param name="destinations">The destinations used for gateway publication coordinator.</param>
    public void RememberDiscovery(string clusterId, PluginBindingSnapshot binding, IReadOnlyDictionary<string, DestinationConfig> destinations)
        => _discoveries[clusterId] = (binding, destinations);

    /// <summary>
    /// Carries discovered destinations forward when the candidate keeps the same discovery binding.
    /// </summary>
    /// <param name="candidate">The proposed snapshot that may reuse existing discovery results.</param>
    public GatewaySnapshot PreserveDiscovery(GatewaySnapshot candidate)
    {
        var clusters = candidate.Clusters.Select(cluster =>
        {
            if (!_discoveries.TryGetValue(cluster.ClusterId, out var discovered))
            {
                return cluster;
            }

            var binding = DiscoveryBinding(candidate, cluster.ClusterId);
            if (binding == discovered.Binding)
            {
                return cluster with { Destinations = discovered.Destinations };
            }

            return cluster;
        }).ToImmutableArray();
        return candidate with { Clusters = clusters };
    }

    /// <summary>
    /// Clears discovery results whose bindings no longer match the published snapshot.
    /// </summary>
    /// <param name="snapshot">The snapshot that is now active.</param>
    public void Published(GatewaySnapshot snapshot)
    {
        foreach (var (clusterId, discovery) in _discoveries.ToArray())
        {
            if (DiscoveryBinding(snapshot, clusterId) != discovery.Binding)
            {
                _discoveries.Remove(clusterId);
            }
        }
    }

    /// <summary>
    /// Finds the service discovery binding for a cluster in the snapshot.
    /// </summary>
    /// <param name="snapshot">The compiled routes, clusters, and policies to use for this operation.</param>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    public static PluginBindingSnapshot? DiscoveryBinding(GatewaySnapshot snapshot, string clusterId) =>
        snapshot.ClusterPlugins.TryGetValue(clusterId, out var bindings)
            ? bindings.FirstOrDefault(binding => binding.PluginId == "service-discovery") : null;
}

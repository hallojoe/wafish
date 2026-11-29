using Wafish.Storage;

namespace Wafish.Infrastructure.State;

/// <summary>
/// Helper methods for circuit key generation and parsing.
/// </summary>
public static class CircuitKeyHelper
{
    /// <summary>
    /// Build a stable circuit key from cluster and destination identifiers.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="clusterUid">The stable identifier of the cluster, which persists through renames.</param>
    /// <param name="destinationKey">The destination key used for circuit key helper.</param>
    public static string BuildCircuitKey(string clusterId, string? clusterUid, string? destinationKey)
    {
        var resolvedClusterUid = string.IsNullOrEmpty(clusterUid) && !string.IsNullOrEmpty(clusterId)
            ? StableUid.FromKey("cluster", clusterId) : clusterUid;
        return $"{resolvedClusterUid}:{ResolveDestinationUid(destinationKey)}";
    }

    /// <summary>
    /// Resolve a destination UID from a destination key.
    /// </summary>
    /// <param name="destinationKey">The destination key used for circuit key helper.</param>
    public static string ResolveDestinationUid(string? destinationKey)
        => string.IsNullOrWhiteSpace(destinationKey) ? "any" : StableUid.FromKey("destination", destinationKey);

    /// <summary>
    /// Parse a circuit key back into cluster ID and destination ID components.
    /// </summary>
    /// <param name="key">The key to parse.</param>
    public static (string ClusterId, string? DestinationId) ParseCircuitKey(string key)
    {
        var lastColon = key.LastIndexOf(':');
        if (lastColon < 0)
        {
            return (key, null);
        }

        var cluster = key[..lastColon];
        var dest = key[(lastColon + 1)..];
        return dest == "any" ? (cluster, null) : (cluster, dest);
    }
}

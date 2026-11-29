using Wafish.Models;
using Wafish.Storage;
namespace Wafish.Services;

/// <summary>
/// Writes the configuration snapshot used to restore gateway state.
/// </summary>
/// <param name="snapshots">The repository used to access configuration snapshot data.</param>
internal sealed class DynamicConfigPersister(IConfigurationSnapshotRepository snapshots) : IDynamicConfigPersister
{
    /// <inheritdoc/>
    public async Task<GatewayDynamicConfig> LoadAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await snapshots.LoadAsync(cancellationToken);
        var config = new GatewayDynamicConfig { Version = snapshot.Version, Routes = snapshot.Routes.ToRouteConfigs() };

        foreach (var entity in snapshot.Clusters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cluster = entity.ToClusterConfig();
            cluster.Config = cluster.Config with
            {
                Destinations = snapshot.Destinations.Where(d => d.ClusterId == entity.ClusterId).ToList().ToDestinations()
            };
            config.Clusters.Add(cluster);
        }

        return config;
    }

    /// <inheritdoc/>
    public Task SaveAsync(GatewayDynamicConfig config, string operationName, string? targetName = null)
        => snapshots.SaveAsync(ToSnapshot(config), config.Version - 1);

    /// <summary>
    /// Converts the supplied data to snapshot.
    /// </summary>
    /// <param name="config">The route and cluster state used for this configuration operation.</param>
    internal static ConfigurationSnapshot ToSnapshot(GatewayDynamicConfig config) => new(config.Version,
            config.Routes.Select(r => r.ToEntity()).ToList(),
            config.Clusters.Select(c => c.ToEntity()).ToList(),
            config.Clusters.SelectMany(c => (c.Config.Destinations ?? new Dictionary<string, Yarp.ReverseProxy.Configuration.DestinationConfig>())
                .Select(d => d.ToEntity(c.Config.ClusterId))).ToList());
}

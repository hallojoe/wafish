namespace Wafish.Storage;

/// <summary>
/// Atomic route, cluster, destination, and version storage.
/// </summary>
public interface IConfigurationSnapshotRepository
{
    /// <summary>
    /// Loads configuration snapshot for the current operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<ConfigurationSnapshot> LoadAsync(CancellationToken ct = default);

    /// <summary>
    /// Saves configuration snapshot for later use.
    /// </summary>
    /// <param name="snapshot">The snapshot to persist.</param>
    /// <param name="expectedVersion">The revision the caller expects before applying the update.</param>
    /// <param name="ct">A token that cancels the write.</param>
    Task SaveAsync(ConfigurationSnapshot snapshot, long expectedVersion, CancellationToken ct = default);
}

/// <summary>
/// Captures configuration state at a point in time.
/// </summary>
/// <param name="Version">The revision to read, validate, or assign.</param>
/// <param name="Routes">The routes included in this configuration snapshot.</param>
/// <param name="Clusters">The clusters included in this configuration snapshot.</param>
/// <param name="Destinations">The destinations included in this configuration snapshot.</param>
public sealed record ConfigurationSnapshot(long Version, IReadOnlyList<RouteEntity> Routes,
    IReadOnlyList<ClusterEntity> Clusters, IReadOnlyList<DestinationEntity> Destinations);

/// <summary>
/// Signals a configuration version conflict failure to the caller.
/// </summary>
/// <param name="expected">The expected included in this configuration version conflict exception.</param>
/// <param name="actual">The actual included in this configuration version conflict exception.</param>
public sealed class ConfigurationVersionConflictException(long expected, long actual)
    : Exception($"Configuration version conflict: expected {expected}, stored {actual}.")
{
    public long ExpectedVersion { get; } = expected;
    public long ActualVersion { get; } = actual;
}

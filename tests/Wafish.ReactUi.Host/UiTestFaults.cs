using Wafish.Services;
using Wafish.Storage;
using Wafish.Storage.Sqlite;

namespace Wafish.ReactUi.Host;

/// <summary>
/// Process-selected faults; no control endpoints are registered.
/// </summary>
/// <param name="profile">The profile included in this UI test faults.</param>
internal sealed class UiTestFaults(string profile)
{
    public volatile bool Armed;
    public bool FailActivation => Armed && profile == "activation-failure";

    /// <summary>
    /// Handles before save.
    /// </summary>
    /// <param name="inner">The inner used for UI test faults.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task BeforeSaveAsync(SqliteConfigurationSnapshotRepository inner, CancellationToken cancellationToken)
    {
        if (!Armed)
        {
            return;
        }

        if (profile == "version-conflict")
        {
            var current = await inner.LoadAsync(cancellationToken);
            await inner.SaveAsync(current with { Version = current.Version + 1 }, current.Version, cancellationToken);
            throw new ConfigurationVersionConflictException(current.Version, current.Version + 1);
        }
        if (profile == "delayed-failure")
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5), cancellationToken);
        }

        if (profile is "storage-failure" or "delayed-failure")
        {
            throw new IOException("Fixture storage write failed.");
        }
    }
}

/// <summary>
/// Reads and writes persisted UI test snapshot data.
/// </summary>
/// <param name="inner">The repository used to access SQLite configuration snapshot data.</param>
/// <param name="faults">The faults included in this UI test snapshot.</param>
internal sealed class UiTestSnapshotRepository(SqliteConfigurationSnapshotRepository inner, UiTestFaults faults) : IConfigurationSnapshotRepository
{
    /// <inheritdoc/>
    public Task<ConfigurationSnapshot> LoadAsync(CancellationToken ct = default) => inner.LoadAsync(ct);

    /// <inheritdoc/>
    public async Task SaveAsync(ConfigurationSnapshot snapshot, long expectedVersion, CancellationToken ct = default)
    {
        await faults.BeforeSaveAsync(inner, ct);
        await inner.SaveAsync(snapshot, expectedVersion, ct);
    }
}

/// <summary>
/// Coordinates UI test snapshot publisher operations for the test host.
/// </summary>
/// <param name="faults">The faults included in this UI test snapshot publisher.</param>
internal sealed class UiTestSnapshotPublisher(UiTestFaults faults) : IGatewaySnapshotPublisher
{
    private readonly GatewaySnapshotPublisher _inner = new();
    public GatewaySnapshot Current => _inner.Current;

    /// <inheritdoc/>
    public GatewaySnapshot Publish(GatewaySnapshot snapshot) => faults.FailActivation
        ? throw new InvalidOperationException("Fixture activation failed.") : _inner.Publish(snapshot);
}

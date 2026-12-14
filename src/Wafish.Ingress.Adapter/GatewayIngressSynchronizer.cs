using Wafish.Services;

namespace Wafish.Ingress.Adapter;

/// <summary>Indicates that the requested gateway snapshot is no longer active.</summary>
public sealed class IngressSnapshotConflictException() : InvalidOperationException("The active gateway snapshot has changed.");

/// <summary>Explicitly deploys approved active hostnames through a single Wafish proxy origin.</summary>
/// <remarks>The host must verify that the origin is a dedicated proxy-only listener before each deployment.</remarks>
public sealed class GatewayIngressSynchronizer
{
    private readonly IGatewaySnapshotPublisher _snapshots;
    private readonly IngressDeploymentCoordinator _coordinator;
    private readonly string[] _approvedHosts;
    private readonly Uri _proxyOrigin;
    private readonly NativeIngressOwnership? _ownership;
    private readonly NativeApplicationSelection? _selection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public GatewayIngressSynchronizer(IGatewaySnapshotPublisher snapshots, IngressDeploymentCoordinator coordinator,
        IReadOnlyCollection<string> approvedHosts, Uri proxyOrigin)
        : this(snapshots, coordinator, approvedHosts, proxyOrigin, null)
    {
    }

    public GatewayIngressSynchronizer(IGatewaySnapshotPublisher snapshots, IngressDeploymentCoordinator coordinator,
        IReadOnlyCollection<string> approvedHosts, Uri proxyOrigin, NativeIngressOwnership? ownership)
        : this(snapshots, coordinator, approvedHosts, proxyOrigin, ownership, null)
    {
    }

    public GatewayIngressSynchronizer(IGatewaySnapshotPublisher snapshots, IngressDeploymentCoordinator coordinator,
        IReadOnlyCollection<string> approvedHosts, Uri proxyOrigin, NativeIngressOwnership? ownership, NativeApplicationSelection? selection)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(approvedHosts);
        if (approvedHosts.Count == 0)
        {
            throw new ArgumentException("At least one explicitly approved hostname is required.", nameof(approvedHosts));
        }

        _snapshots = snapshots;
        _coordinator = coordinator;
        _approvedHosts = approvedHosts.ToArray();
        _proxyOrigin = proxyOrigin;
        _ownership = ownership;
        if (selection is not null && ownership is null)
        {
            throw new ArgumentException("Managed selection requires a host-approved catalog.");
        }
        _selection = selection;
        _ = Project(GatewaySnapshot.Empty);
    }

    /// <summary>The origin supplied by the trusted host configuration.</summary>
    public Uri ProxyOrigin => _proxyOrigin;

    /// <summary>The last native deployment observation. Its sequence is independent of the gateway snapshot version.</summary>
    public IngressDeploymentStatus Status => _coordinator.Status;

    /// <summary>The selected provider, supplied by the trusted host.</summary>
    public string Provider => _coordinator.Provider;

    public bool ManagesApplications => _selection is not null;

    public NativeApplicationCatalogView GetApplications()
    {
        var selection = _selection?.Current ?? throw new InvalidOperationException("Application selection is not enabled.");
        return new(selection.Revision, _ownership!.Applications, selection.EnabledIds);
    }

    /// <summary>Saves desired selection only. This never writes provider configuration.</summary>
    public async Task<NativeApplicationCatalogView> SaveApplicationsAsync(long expectedRevision, IReadOnlyCollection<string> enabledIds,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var selection = _selection ?? throw new InvalidOperationException("Application selection is not enabled.");
            EnsureActive(_snapshots.Current);
            _ownership!.ValidateGatewayRoutes(_snapshots.Current.Routes);
            cancellationToken.ThrowIfCancellationRequested();
            selection.Save(expectedRevision, enabledIds);
            return GetApplications();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Returns the current desired configuration without side effects.</summary>
    public IngressConfiguration Preview()
    {
        var snapshot = _snapshots.Current;
        EnsureActive(snapshot);
        return Project(snapshot);
    }

    /// <summary>Returns a consistent preview and selection revision for a managed catalog.</summary>
    public (IngressConfiguration Configuration, long? SelectionRevision) PreviewSelection()
    {
        var snapshot = _snapshots.Current;
        EnsureActive(snapshot);
        var selection = _selection?.Current;
        var configuration = _ownership?.Project(snapshot, _approvedHosts, _proxyOrigin, selection?.EnabledIds)
            ?? GatewayIngressPreview.Project(snapshot, _approvedHosts, _proxyOrigin);
        return (configuration, selection?.Revision);
    }

    /// <summary>Deploys the revision explicitly selected by the operator.</summary>
    public Task<IngressDeploymentStatus> SynchronizeAsync(long expectedSnapshotRevision, CancellationToken cancellationToken = default) =>
        SynchronizeAsync(expectedSnapshotRevision, null, cancellationToken);

    public async Task<IngressDeploymentStatus> SynchronizeAsync(long expectedSnapshotRevision, long? expectedSelectionRevision,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = _snapshots.Current;
            EnsureActive(snapshot);
            if (snapshot.Version != expectedSnapshotRevision)
            {
                throw new IngressSnapshotConflictException();
            }

            if (_selection is not null && _selection.Current.Revision != expectedSelectionRevision)
            {
                throw new NativeApplicationSelectionConflictException();
            }
            var configuration = Project(snapshot);
            var result = await _coordinator.SynchronizeDesiredAsync(configuration, cancellationToken);

            // The provider may have accepted the old revision while a new one was published.
            // Report the conflict; do not pretend to undo a completed external deployment.
            if (_snapshots.Current.Version != snapshot.Version)
            {
                throw new IngressSnapshotConflictException();
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reconciles a single current snapshot without automatically bootstrapping or repairing drift.</summary>
    public async Task<IngressReconciliationResult> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        if (_selection is not null)
        {
            return new(IngressReconciliationOutcome.ManualSynchronizationRequired, Status);
        }
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = _snapshots.Current;
            EnsureActive(snapshot);
            var configuration = Project(snapshot);
            var result = await _coordinator.ReconcileDesiredAsync(configuration, cancellationToken);
            if (_snapshots.Current.Version != snapshot.Version)
            {
                throw new IngressSnapshotConflictException();
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private IngressConfiguration Project(GatewaySnapshot snapshot) =>
        _ownership?.Project(snapshot, _approvedHosts, _proxyOrigin, _selection?.Current.EnabledIds) ??
        GatewayIngressPreview.Project(snapshot, _approvedHosts, _proxyOrigin);

    private static void EnsureActive(GatewaySnapshot snapshot)
    {
        if (snapshot.Version <= 0)
        {
            throw new InvalidOperationException("No active gateway snapshot is available.");
        }
    }
}

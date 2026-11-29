using Wafish.Models;
using Wafish.Storage;
namespace Wafish.Services;

/// <summary>
/// Caller holds the configuration lock for this scope.
/// </summary>
internal sealed class ConfigurationMutation : IDisposable
{
    private readonly DynamicConfigState _state;
    private readonly CancellationToken _cancellationToken;
    private readonly IDynamicConfigPersister _persister;
    private readonly IDynamicConfigPublisher _publisher;
    private readonly DeferredConfigChangeAuditLog _audit;
    public GatewayDynamicConfig Config { get; private set; }

    /// <summary>
    /// Creates an instance of <see cref="ConfigurationMutation"/> with the supplied inputs.
    /// </summary>
    /// <param name="state">The state used for configuration mutation.</param>
    /// <param name="persister">The persister used for configuration mutation.</param>
    /// <param name="publisher">The publisher used for configuration mutation.</param>
    /// <param name="audit">The audit used for configuration mutation.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public ConfigurationMutation(DynamicConfigState state, IDynamicConfigPersister persister,
        IDynamicConfigPublisher publisher, DeferredConfigChangeAuditLog audit, CancellationToken cancellationToken = default)
    {
        _state = state;
        _cancellationToken = cancellationToken;
        _persister = persister;
        _publisher = publisher;
        _audit = audit;
        Config = DynamicConfigState.Clone(state.Config);
        audit.Begin();
    }

    /// <summary>
    /// Prepares the candidate, writes it to storage, then publishes the active configuration and audit result.
    /// </summary>
    /// <param name="operation">The mutation name used in audit records and error logs.</param>
    /// <param name="target">The optional route, cluster, or other target recorded in the audit entry.</param>
    /// <param name="message">The optional text returned when the mutation succeeds.</param>
    public async Task<RouteOperationResult> CommitAsync(string operation, string? target = null, string? message = null)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_state.Version != _state.PersistedVersion)
        {
            return Failure(ConfigurationUpdateStatus.ActivationFailed,
                "A stored revision is not active. Restart the host before another update.");
        }

        Config = DynamicConfigState.Clone(Config);
        Config.Version = _state.PersistedVersion + 1;
        Config.LastModified = DateTime.UtcNow;

        // Always repair references after implicit cluster creation or renaming.
        foreach (var route in Config.Routes)
        {
            route.ClusterUid = DynamicConfigState.ResolveClusterUid(Config, route.Config.ClusterId);
        }

        Action activate;

        try
        {
            activate = await _publisher.PrepareAsync(Config, Config.Version, _cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failure(ConfigurationUpdateStatus.ValidationRejected, ex.Message);
        }

        _cancellationToken.ThrowIfCancellationRequested();

        // Once storage starts, retain ownership through activation. Caller cancellation cannot undo a commit.
        try
        {
            await _persister.SaveAsync(Config, operation, target);
        }
        catch (ConfigurationVersionConflictException ex)
        {
            return Failure(ConfigurationUpdateStatus.VersionConflict, ex.Message) with { PersistedVersion = ex.ActualVersion };
        }
        catch (Exception ex)
        {
            _state.LogFailure?.Invoke(ex, operation);
            return Failure(ConfigurationUpdateStatus.StorageFailed, "Configuration storage failed. The active configuration is unchanged.");
        }

        _state.PersistedVersion = Config.Version;

        try
        {
            activate();
        }
        catch (Exception ex)
        {
            _state.LogFailure?.Invoke(ex, operation);
            return Failure(ConfigurationUpdateStatus.ActivationFailed,
                "Configuration was stored but activation failed. Restart the host to apply the stored revision.");
        }

        _state.Config = Config;
        _audit.Commit();
        return new(true, message ?? "Configuration applied")
        {
            Status = ConfigurationUpdateStatus.Applied,
            ActiveVersion = _state.Version,
            PersistedVersion = _state.PersistedVersion
        };
    }

    /// <summary>
    /// Handles failure configuration mutation.
    /// </summary>
    /// <param name="status">The status used for configuration mutation.</param>
    /// <param name="message">The diagnostic or user-facing text to report.</param>
    private RouteOperationResult Failure(ConfigurationUpdateStatus status, string message)
        => new(false, message) { Status = status, ActiveVersion = _state.Version, PersistedVersion = _state.PersistedVersion };

    /// <inheritdoc/>
    public void Dispose() => _audit.Discard();
}

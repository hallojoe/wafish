using Wafish.Models;
using Wafish.Storage.Entities;

namespace Wafish.Services;

/// <summary>
/// Complete desired configuration and binding sets, protected by independent revisions.
/// </summary>
/// <param name="Configuration">The configuration included in this configuration change set request.</param>
/// <param name="ExpectedBindingRevision">The expected binding revision included in this configuration change set request.</param>
/// <param name="Bindings">The bindings included in this configuration change set request.</param>
public sealed record ConfigurationChangeSetRequest(ConfigurationChangeRequest Configuration,
    long ExpectedBindingRevision, IReadOnlyList<PluginBindingEntity> Bindings);

/// <summary>
/// Reports validation, version checks, and the planned changes before configuration is committed.
/// </summary>
/// <param name="Valid">The valid included in this configuration change set preview.</param>
/// <param name="ActiveVersion">The active version included in this configuration change set preview.</param>
/// <param name="PersistedVersion">The persisted version included in this configuration change set preview.</param>
/// <param name="ActiveBindingRevision">The active binding revision included in this configuration change set preview.</param>
/// <param name="PersistedBindingRevision">The persisted binding revision included in this configuration change set preview.</param>
/// <param name="Actor">The actor included in this configuration change set preview.</param>
/// <param name="Normalized">The normalized included in this configuration change set preview.</param>
/// <param name="Changes">The changes included in this configuration change set preview.</param>
/// <param name="Errors">The errors included in this configuration change set preview.</param>
public sealed record ConfigurationChangeSetPreview(bool Valid, long ActiveVersion, long PersistedVersion,
    long? ActiveBindingRevision, long PersistedBindingRevision, string Actor,
    ConfigurationChangeSetRequest? Normalized, IReadOnlyList<ConfigurationChange> Changes, IReadOnlyList<string> Errors)
{
    public bool Conflict { get; init; }
}

/// <summary>
/// Reports the outcome of the configuration change set operation.
/// </summary>
/// <param name="Configuration">The configuration included in this configuration change set result.</param>
/// <param name="ActiveBindingRevision">The active binding revision included in this configuration change set result.</param>
/// <param name="PersistedBindingRevision">The persisted binding revision included in this configuration change set result.</param>
/// <param name="Actor">The actor included in this configuration change set result.</param>
/// <param name="CorrelationId">The correlation ID included in this configuration change set result.</param>
public sealed record ConfigurationChangeSetResult(RouteOperationResult Configuration, long? ActiveBindingRevision,
    long? PersistedBindingRevision, string Actor, string CorrelationId);

/// <summary>
/// Defines the operations that callers use for configuration change set service.
/// </summary>
public interface IConfigurationChangeSetService
{
    /// <summary>
    /// Shows the result of change set without applying changes.
    /// </summary>
    /// <param name="request">The request used for configuration change set.</param>
    /// <param name="actor">The actor used for configuration change set.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<ConfigurationChangeSetPreview> PreviewChangeSetAsync(ConfigurationChangeSetRequest request, string actor, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies change set to the current operation.
    /// </summary>
    /// <param name="request">The request used for configuration change set.</param>
    /// <param name="actor">The actor used for configuration change set.</param>
    /// <param name="idempotencyKey">The key the caller reuses when retrying the same mutation.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<ConfigurationChangeSetResult> ApplyChangeSetAsync(ConfigurationChangeSetRequest request, string actor, string idempotencyKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runtime validation and preparation without a dependency from core to the runtime assembly.
/// </summary>
public interface IConfigurationChangeSetRuntime
{
    /// <summary>
    /// Checks the supplied bindings before it is used by configuration change set runtime.
    /// </summary>
    /// <param name="bindings">The bindings to check before use.</param>
    void Validate(IReadOnlyList<PluginBindingEntity> bindings);

    /// <summary>
    /// Prepares configuration change set runtime for the next stage.
    /// </summary>
    /// <param name="bindings">The bindings used for configuration change set runtime.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<IConfigurationChangeSetPreparation> PrepareAsync(IReadOnlyList<PluginBindingEntity> bindings, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the operations that callers use for configuration change set preparation.
/// </summary>
public interface IConfigurationChangeSetPreparation : IAsyncDisposable
{
    /// <summary>
    /// Commits configuration change set preparation so callers can use the new state.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task CommitAsync(CancellationToken cancellationToken);
}

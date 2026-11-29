using Wafish.Models;
using Microsoft.Extensions.Logging;

namespace Wafish.Services;

/// <summary>
/// Shared base class for <see cref="RouteConfigManager"/> and <see cref="ClusterConfigManager"/>.
/// Provides the common lock/publish/persist pattern so each CRUD method only needs to
/// implement its domain logic.
/// </summary>
internal abstract class ConfigManagerBase
{
    protected readonly DynamicConfigState State;
    protected readonly SemaphoreSlim Semaphore;
    protected readonly IDynamicConfigPersister Persister;
    protected readonly IDynamicConfigPublisher Publisher;
    protected readonly IConfigChangeAuditLog AuditLog;

    /// <summary>
    /// Creates an instance of <see cref="ConfigManagerBase"/> with the supplied inputs.
    /// </summary>
    /// <param name="state">The state used for config manager base.</param>
    /// <param name="semaphore">The semaphore used for config manager base.</param>
    /// <param name="persister">The persister used for config manager base.</param>
    /// <param name="publisher">The publisher used for config manager base.</param>
    /// <param name="auditLog">The audit log used for config manager base.</param>
    protected ConfigManagerBase(
        DynamicConfigState state,
        SemaphoreSlim semaphore,
        IDynamicConfigPersister persister,
        IDynamicConfigPublisher publisher,
        IConfigChangeAuditLog auditLog)
    {
        State = state;
        Semaphore = semaphore;
        Persister = persister;
        Publisher = publisher;
        AuditLog = auditLog;
    }

    /// <summary>
    /// Execute a CRUD operation under lock. The <paramref name="action"/> receives the mutable
    /// <see cref="GatewayDynamicConfig"/> and returns a result. On success the config is
    /// validated, persisted atomically, and then published to YARP.
    /// </summary>
    /// <param name="operationName">The operation name used for config manager base.</param>
    /// <param name="targetName">The target name used for config manager base.</param>
    /// <param name="action">The action used for config manager base.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    protected async Task<RouteOperationResult> ExecuteWithLockAsync(
        string operationName,
        string? targetName,
        Func<GatewayDynamicConfig, Task<RouteOperationResult>> action, CancellationToken cancellationToken = default)
    {
        await Semaphore.WaitAsync(cancellationToken);

        try
        {
            State.EnsureInitialized();
            using var mutation = new ConfigurationMutation(State, Persister, Publisher, (DeferredConfigChangeAuditLog)AuditLog, cancellationToken);
            var result = await action(mutation.Config);
            return result.Success
                ? await mutation.CommitAsync(operationName, targetName, result.Message)
                : result with { ActiveVersion = State.Version, PersistedVersion = State.PersistedVersion };
        }
        finally
        {
            Semaphore.Release();
        }
    }

    /// <summary>
    /// Execute a read-only operation under lock.
    /// </summary>
    /// <param name="action">The action used for config manager base.</param>
    protected async Task<T> ExecuteReadWithLockAsync<T>(Func<GatewayDynamicConfig, T> action)
    {
        await Semaphore.WaitAsync();

        try
        {
            State.EnsureInitialized();
            return action(State.Config);
        }
        finally
        {
            Semaphore.Release();
        }
    }

    /// <summary>
    /// Overridden by subclasses to provide typed logger for persist errors.
    /// </summary>
    /// <param name="ex">The exception that caused the failure.</param>
    /// <param name="operationName">The operation name used for config manager base.</param>
    /// <param name="targetName">The target name used for config manager base.</param>
    protected abstract void LogPersistError(Exception ex, string operationName, string? targetName);
}

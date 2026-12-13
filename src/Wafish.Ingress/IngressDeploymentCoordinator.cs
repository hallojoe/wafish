using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Wafish.Ingress;

/// <summary>Delivers compiled configuration and checks the provider's observed configuration.</summary>
public interface IIngressDeploymentTarget
{
    string Name { get; }
    Task DeliverAsync(JsonObject configuration, CancellationToken cancellationToken);
    Task<bool> IsObservedAsync(JsonObject configuration, CancellationToken cancellationToken);
}

/// <summary>Describes the latest attempted deployment, not application or TLS health.</summary>
public enum IngressDeploymentPhase
{
    NotStarted,
    Delivering,
    AwaitingObservation,
    Observed,
    Unverified
}

/// <summary>Tracks the desired revision separately from the last observed revision.</summary>
public sealed record IngressDeploymentStatus(
    long? DesiredRevision,
    long? LastObservedRevision,
    IngressDeploymentPhase Phase,
    DateTimeOffset UpdatedAt);

/// <summary>Outcome of one conservative automatic reconciliation attempt.</summary>
public enum IngressReconciliationOutcome
{
    Observed,
    Applied,
    ManualSynchronizationRequired,
    DriftDetected,
    Unverified
}

/// <summary>Reports reconciliation separately from historical deployment evidence.</summary>
public sealed record IngressReconciliationResult(IngressReconciliationOutcome Outcome, IngressDeploymentStatus Status);

/// <summary>Serializes explicit and automatic deployments to one exclusively managed provider.</summary>
/// <remarks>An optional journal preserves deployment evidence across restarts. A successful observation is not a continuous health guarantee.</remarks>
public sealed class IngressDeploymentCoordinator
{
    private readonly IIngressCompiler _compiler;
    private readonly IIngressDeploymentTarget _target;
    private readonly TimeSpan _observationTimeout;
    private readonly TimeSpan _pollInterval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IIngressDeploymentJournal? _journal;
    private readonly string? _journalScope;
    private string? _desiredFingerprint;
    private JsonObject? _lastObservedNative;
    private IngressDeploymentStatus _status = new(null, null, IngressDeploymentPhase.NotStarted, DateTimeOffset.UtcNow);

    public IngressDeploymentCoordinator(IIngressCompiler compiler, IIngressDeploymentTarget target,
        TimeSpan? observationTimeout = null, TimeSpan? pollInterval = null,
        IIngressDeploymentJournal? journal = null, string? journalScope = null)
    {
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(target);
        if (!string.Equals(compiler.Name, target.Name, StringComparison.Ordinal))
        {
            throw new ArgumentException("Compiler and deployment target must belong to the same provider.");
        }

        if (journal is not null && string.IsNullOrWhiteSpace(journalScope))
        {
            throw new ArgumentException("A stable deployment scope is required with a journal.", nameof(journalScope));
        }
        _journal = journal;
        _journalScope = journalScope;
        _compiler = compiler;
        _target = target;
        _observationTimeout = observationTimeout ?? TimeSpan.FromSeconds(15);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        if (_observationTimeout <= TimeSpan.Zero || _pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(observationTimeout), "Observation intervals must be positive.");
        }

        if (_journal?.Load() is { } saved)
        {
            if (saved.Provider != _compiler.Name || saved.Scope != _journalScope ||
                saved.Status is null || saved.Status.DesiredRevision is not long desired || desired < 0 ||
                saved.Fingerprint is null || saved.Fingerprint.Length != 64 || !saved.Fingerprint.All(Uri.IsHexDigit) ||
                saved.Status.LastObservedRevision is long observed && (observed < 0 || observed > desired))
            {
                throw new InvalidDataException("Ingress journal belongs to another deployment or contains invalid state.");
            }

            _desiredFingerprint = saved.Fingerprint;
            // Last observation is historical after restart, never a current health claim.
            _status = saved.Status with { Phase = IngressDeploymentPhase.Unverified, UpdatedAt = DateTimeOffset.UtcNow };
        }
    }

    /// <summary>Returns the last immutable deployment status.</summary>
    public IngressDeploymentStatus Status => Volatile.Read(ref _status);

    /// <summary>The selected native ingress provider.</summary>
    public string Provider => _compiler.Name;

    /// <summary>Validates, delivers and observes one revision. Invalid or stale input never reaches the provider.</summary>
    public Task<IngressDeploymentStatus> DeployAsync(IngressConfiguration configuration, CancellationToken cancellationToken = default) =>
        DeployCoreAsync(configuration, false, cancellationToken);

    /// <summary>Synchronizes desired content using an independent, monotonic deployment sequence.</summary>
    /// <remarks>Use one revision mode per coordinator and journal scope. The compiler must not encode the input revision into native content.</remarks>
    public Task<IngressDeploymentStatus> SynchronizeDesiredAsync(IngressConfiguration configuration, CancellationToken cancellationToken = default) =>
        DeployCoreAsync(configuration, true, cancellationToken);

    private async Task<IngressDeploymentStatus> DeployCoreAsync(IngressConfiguration configuration, bool assignRevision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentOutOfRangeException.ThrowIfNegative(configuration.Revision);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await DeployUnderGateAsync(configuration, assignRevision, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reconciles only previously authorized, exclusively owned infrastructure.</summary>
    /// <remarks>Never bootstraps or repairs drift automatically. Changed content needs a verified previous configuration.</remarks>
    public async Task<IngressReconciliationResult> ReconcileDesiredAsync(IngressConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentOutOfRangeException.ThrowIfNegative(configuration.Revision);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var native = _compiler.Compile(configuration);
            var fingerprint = Fingerprint(native);
            var previous = Status;
            if (previous.DesiredRevision is not long revision)
            {
                return new(IngressReconciliationOutcome.ManualSynchronizationRequired, previous);
            }

            if (_desiredFingerprint == fingerprint)
            {
                var current = await ObserveOnceAsync(native, revision, previous.LastObservedRevision, fingerprint, cancellationToken);
                return new(current.Phase == IngressDeploymentPhase.Observed
                    ? IngressReconciliationOutcome.Observed : IngressReconciliationOutcome.DriftDetected, current);
            }

            // After a restart, changed content cannot prove the previously deployed configuration from a hash alone.
            // A failed deployment also invalidates the cached baseline if its fingerprint no longer matches intent.
            if (_lastObservedNative is not { } baseline || _desiredFingerprint is not { } baselineFingerprint ||
                Fingerprint(baseline) != baselineFingerprint)
            {
                return new(IngressReconciliationOutcome.ManualSynchronizationRequired, previous);
            }

            var verified = await ObserveOnceAsync(baseline, revision, previous.LastObservedRevision, baselineFingerprint, cancellationToken);
            if (verified.Phase != IngressDeploymentPhase.Observed)
            {
                return new(IngressReconciliationOutcome.DriftDetected, verified);
            }

            var result = await DeployUnderGateAsync(configuration, true, cancellationToken);
            return new(result.Phase == IngressDeploymentPhase.Observed
                ? IngressReconciliationOutcome.Applied : IngressReconciliationOutcome.Unverified, result);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IngressDeploymentStatus> DeployUnderGateAsync(IngressConfiguration configuration, bool assignRevision,
        CancellationToken cancellationToken)
    {
        var native = _compiler.Compile(configuration);
        var fingerprint = Fingerprint(native);
        var previous = Status;
        if (assignRevision)
        {
            if (previous.DesiredRevision is long existing && _desiredFingerprint == fingerprint)
            {
                configuration = configuration with { Revision = existing };
                // Re-observe before skipping a write, including on process restart.
                var observed = await ObserveOnceAsync(native, configuration.Revision, previous.LastObservedRevision, fingerprint, cancellationToken);
                if (observed.Phase == IngressDeploymentPhase.Observed)
                {
                    return observed;
                }
            }
            else
            {
                configuration = configuration with { Revision = checked((previous.DesiredRevision ?? 0) + 1) };
            }
        }

        if (previous.DesiredRevision is long desired &&
            (configuration.Revision < desired || (configuration.Revision == desired && _desiredFingerprint != fingerprint)))
        {
            throw new InvalidOperationException("Stale revision or different configuration with the same revision.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        // Persist intent before touching the external provider.
        SaveStatus(configuration.Revision, previous.LastObservedRevision, IngressDeploymentPhase.Delivering, fingerprint);
        try
        {
            await _target.DeliverAsync((JsonObject)native.DeepClone(), cancellationToken);
            SaveStatus(configuration.Revision, previous.LastObservedRevision, IngressDeploymentPhase.AwaitingObservation, fingerprint);

            using var observation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            observation.CancelAfter(_observationTimeout);
            try
            {
                while (!await _target.IsObservedAsync((JsonObject)native.DeepClone(), observation.Token))
                {
                    await Task.Delay(_pollInterval, observation.Token);
                }
                observation.Token.ThrowIfCancellationRequested();
                SaveStatus(configuration.Revision, configuration.Revision, IngressDeploymentPhase.Observed, fingerprint);
                _lastObservedNative = (JsonObject)native.DeepClone();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && observation.IsCancellationRequested)
            {
                SaveStatus(configuration.Revision, previous.LastObservedRevision, IngressDeploymentPhase.Unverified, fingerprint);
            }
            return Status;
        }
        catch
        {
            // A failed or cancelled write can have reached the provider. Do not claim rollback.
            MarkUnverified(configuration.Revision, previous.LastObservedRevision, fingerprint);
            throw;
        }
    }

    /// <summary>Rechecks a previously attempted revision without writing provider configuration.</summary>
    public async Task<IngressDeploymentStatus> RecheckAsync(IngressConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var native = _compiler.Compile(configuration);
            var fingerprint = Fingerprint(native);
            var previous = Status;
            if (previous.DesiredRevision != configuration.Revision || _desiredFingerprint != fingerprint)
            {
                throw new InvalidOperationException("Recheck requires the exact previously attempted revision and configuration.");
            }

            return await ObserveOnceAsync(native, configuration.Revision, previous.LastObservedRevision, fingerprint, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IngressDeploymentStatus> ObserveOnceAsync(JsonObject native, long revision, long? previouslyObserved,
        string fingerprint, CancellationToken cancellationToken)
    {
        try
        {
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            observation.CancelAfter(_observationTimeout);
            var matched = await _target.IsObservedAsync((JsonObject)native.DeepClone(), observation.Token);
            observation.Token.ThrowIfCancellationRequested();
            SaveStatus(revision, matched ? revision : previouslyObserved,
                matched ? IngressDeploymentPhase.Observed : IngressDeploymentPhase.Unverified, fingerprint);
            if (matched)
            {
                _lastObservedNative = (JsonObject)native.DeepClone();
            }
            return Status;
        }
        catch
        {
            MarkUnverified(revision, previouslyObserved, fingerprint);
            throw;
        }
    }

    private static string Fingerprint(JsonObject configuration) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configuration.ToJsonString())));

    private void SaveStatus(long desired, long? observed, IngressDeploymentPhase phase, string fingerprint)
    {
        var next = new IngressDeploymentStatus(desired, observed, phase, DateTimeOffset.UtcNow);
        _journal?.Save(new IngressDeploymentRecord(_compiler.Name, _journalScope!, fingerprint, next));
        _desiredFingerprint = fingerprint;
        Volatile.Write(ref _status, next);
    }

    private void MarkUnverified(long desired, long? observed, string fingerprint)
    {
        try
        {
            SaveStatus(desired, observed, IngressDeploymentPhase.Unverified, fingerprint);
        }
        catch
        {
            // Preserve the original failure. The durable intent may still exist; do not report success.
            _desiredFingerprint = fingerprint;
            Volatile.Write(ref _status, new IngressDeploymentStatus(desired, observed, IngressDeploymentPhase.Unverified, DateTimeOffset.UtcNow));
        }
    }
}

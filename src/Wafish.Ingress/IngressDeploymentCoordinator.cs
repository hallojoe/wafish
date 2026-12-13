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

/// <summary>Serializes explicit deployments to one exclusively managed provider.</summary>
/// <remarks>State is process-local. A successful observation is not a continuous health guarantee.</remarks>
public sealed class IngressDeploymentCoordinator
{
    private readonly IIngressCompiler _compiler;
    private readonly IIngressDeploymentTarget _target;
    private readonly TimeSpan _observationTimeout;
    private readonly TimeSpan _pollInterval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _desiredFingerprint;
    private IngressDeploymentStatus _status = new(null, null, IngressDeploymentPhase.NotStarted, DateTimeOffset.UtcNow);

    public IngressDeploymentCoordinator(IIngressCompiler compiler, IIngressDeploymentTarget target,
        TimeSpan? observationTimeout = null, TimeSpan? pollInterval = null)
    {
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(target);
        if (!string.Equals(compiler.Name, target.Name, StringComparison.Ordinal))
        {
            throw new ArgumentException("Compiler and deployment target must belong to the same provider.");
        }

        _compiler = compiler;
        _target = target;
        _observationTimeout = observationTimeout ?? TimeSpan.FromSeconds(15);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        if (_observationTimeout <= TimeSpan.Zero || _pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(observationTimeout), "Observation intervals must be positive.");
        }
    }

    /// <summary>Returns the last immutable deployment status.</summary>
    public IngressDeploymentStatus Status => Volatile.Read(ref _status);

    /// <summary>Validates, delivers and observes one revision. Invalid or stale input never reaches the provider.</summary>
    public async Task<IngressDeploymentStatus> DeployAsync(IngressConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentOutOfRangeException.ThrowIfNegative(configuration.Revision);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var native = _compiler.Compile(configuration);
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(native.ToJsonString())));
            var previous = Status;
            if (previous.DesiredRevision is long desired &&
                (configuration.Revision < desired || (configuration.Revision == desired && _desiredFingerprint != fingerprint)))
            {
                throw new InvalidOperationException("Stale revision or different configuration with the same revision.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            _desiredFingerprint = fingerprint;
            SetStatus(configuration.Revision, previous.LastObservedRevision, IngressDeploymentPhase.Delivering);
            try
            {
                await _target.DeliverAsync((JsonObject)native.DeepClone(), cancellationToken);
                SetStatus(configuration.Revision, previous.LastObservedRevision, IngressDeploymentPhase.AwaitingObservation);

                using var observation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                observation.CancelAfter(_observationTimeout);
                try
                {
                    while (!await _target.IsObservedAsync((JsonObject)native.DeepClone(), observation.Token))
                    {
                        await Task.Delay(_pollInterval, observation.Token);
                    }
                    observation.Token.ThrowIfCancellationRequested();
                    SetStatus(configuration.Revision, configuration.Revision, IngressDeploymentPhase.Observed);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && observation.IsCancellationRequested)
                {
                    SetStatus(configuration.Revision, previous.LastObservedRevision, IngressDeploymentPhase.Unverified);
                }
                return Status;
            }
            catch
            {
                // A failed or cancelled write can have reached the provider. Do not claim rollback.
                SetStatus(configuration.Revision, previous.LastObservedRevision, IngressDeploymentPhase.Unverified);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SetStatus(long desired, long? observed, IngressDeploymentPhase phase) =>
        Volatile.Write(ref _status, new IngressDeploymentStatus(desired, observed, phase, DateTimeOffset.UtcNow));
}

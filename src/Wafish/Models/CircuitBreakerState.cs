namespace Wafish.Models;

/// <summary>
/// Lists the supported values for circuit status.
/// </summary>
public enum CircuitStatus { Closed, Open, HalfOpen }

/// <summary>
/// Coordinates circuit state operations for the gateway.
/// </summary>
public class CircuitState
{
    public int ActiveAttempts { get; set; }
    public long Generation { get; set; }
    /// <summary>
    /// Per-circuit lock object for protecting all state transitions under concurrency.
    /// </summary>
    public readonly object SyncRoot = new();
    public string ClusterUid { get; set; } = string.Empty;
    public string ClusterKeySnapshot { get; set; } = string.Empty;
    public string DestinationUid { get; set; } = "any";
    public string DestinationKeySnapshot { get; set; } = "any";
    public CircuitStatus Status { get; set; } = CircuitStatus.Closed;
    public int ConsecutiveFailures { get; set; }
    public int FailureThreshold { get; set; }
    public TimeSpan RecoveryTimeout { get; set; }
    public int RecoveryJitterSeconds { get; set; }
    public int MaxHalfOpenAttempts { get; set; }
    public DateTime OpenedAt { get; set; }
    public int HalfOpenRequests { get; set; }
    public Queue<(DateTime Timestamp, bool Failed)> Samples { get; } = new();
    public int SampleFailures { get; set; }
    public double FailureRatio { get; set; } = 0.5;
    public int MinimumThroughput { get; set; } = 10;
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);
    public DateTime LastAccessedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Creates an instance of <see cref="CircuitState"/> with the supplied inputs.
    /// </summary>
    /// <param name="config">The optional config for this operation.</param>
    public CircuitState(CircuitBreakerConfig? config = null)
    {
        ApplyConfig(config ?? new CircuitBreakerConfig());
    }

    /// <summary>
    /// Applies config to the current operation.
    /// </summary>
    /// <param name="config">The config used for circuit state.</param>
    public void ApplyConfig(CircuitBreakerConfig config)
    {
        FailureThreshold = config.FailureThreshold > 0 ? config.FailureThreshold : 5;
        RecoveryTimeout = TimeSpan.FromSeconds(config.RecoveryTimeoutSeconds > 0 ? config.RecoveryTimeoutSeconds : 30);
        RecoveryJitterSeconds = Math.Clamp(config.RecoveryJitterSeconds, 0, 300);
        MaxHalfOpenAttempts = config.HalfOpenMaxAttempts > 0 ? config.HalfOpenMaxAttempts : 1;
        FailureRatio = config.FailureRatio is > 0 and <= 1 ? config.FailureRatio : 0.5;
        MinimumThroughput = config.MinimumThroughput > 0 ? config.MinimumThroughput : 10;
        SamplingDuration = TimeSpan.FromSeconds(config.SamplingDurationSeconds > 0 ? config.SamplingDurationSeconds : 30);
    }
}

/// <summary>
/// Coordinates circuit state info operations for the gateway.
/// </summary>
public class CircuitStateInfo
{
    public string Key { get; set; } = string.Empty;
    public string ClusterUid { get; set; } = string.Empty;
    public string ClusterKeySnapshot { get; set; } = string.Empty;
    public string ClusterName { get; set; } = string.Empty;
    public string DestinationUid { get; set; } = "any";
    public string DestinationKeySnapshot { get; set; } = "any";
    public string Status { get; set; } = "Closed";
    public int ConsecutiveFailures { get; set; }
    public int FailureThreshold { get; set; }
    public TimeSpan RecoveryTimeout { get; set; }
    public int RecoveryTimeoutSeconds { get; set; }
    public int HalfOpenRequests { get; set; }
    public int MaxHalfOpenAttempts { get; set; }
    public DateTime? OpenedAt { get; set; }
    public DateTime LastAccessedAt { get; set; }
}

/// <summary>
/// Internal action determined by circuit breaker lock evaluation.
/// </summary>
public enum CircuitAction { Proceed, RejectOpen, RejectHalfOpen }

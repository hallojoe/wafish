namespace Wafish.Infrastructure.State;

/// <summary>
/// Tracks a period during which the gateway should exclude a destination from selection.
/// </summary>
/// <param name="ClusterId">The configured ID of the destination cluster.</param>
/// <param name="DestinationId">The ID of the destination within its cluster.</param>
/// <param name="Actor">The actor included in this destination maintenance window.</param>
/// <param name="Reason">The reason included in this destination maintenance window.</param>
/// <param name="StartedAt">The started at included in this destination maintenance window.</param>
/// <param name="ExpiresAt">The expires at included in this destination maintenance window.</param>
/// <param name="AllowRecoveryProbes">The allow recovery probes included in this destination maintenance window.</param>
public sealed record DestinationMaintenanceWindow(string ClusterId, string DestinationId, string Actor, string Reason,
    DateTimeOffset StartedAt, DateTimeOffset ExpiresAt, bool AllowRecoveryProbes);

/// <summary>
/// Process-local maintenance windows, independent of circuit failure statistics.
/// </summary>
public interface IDestinationMaintenanceStore
{
    /// <summary>
    /// Sets destination maintenance store for subsequent operations.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="actor">The actor used for destination maintenance store.</param>
    /// <param name="reason">The reason used for destination maintenance store.</param>
    /// <param name="duration">The duration used for destination maintenance store.</param>
    /// <param name="allowRecoveryProbes">The allow recovery probes used for destination maintenance store.</param>
    DestinationMaintenanceWindow Set(string clusterId, string destinationId, string actor, string reason, TimeSpan duration, bool allowRecoveryProbes);

    /// <summary>
    /// Removes destination maintenance store from the current data.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    bool Remove(string clusterId, string destinationId);

    /// <summary>
    /// Returns all for the current operation.
    /// </summary>
    IReadOnlyList<DestinationMaintenanceWindow> GetAll();

    /// <summary>
    /// Checks the conditions for allows traffic.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="recoveryProbe">The recovery probe used for destination maintenance store.</param>
    bool AllowsTraffic(string clusterId, string destinationId, bool recoveryProbe = false);
}

/// <summary>
/// Read-only recovery eligibility. This never consumes a half-open permit.
/// </summary>
public interface ICircuitRecoveryState
{
    /// <summary>
    /// Tests for the recovery probe eligible condition.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    bool IsRecoveryProbeEligible(string clusterId, string destinationId);
}

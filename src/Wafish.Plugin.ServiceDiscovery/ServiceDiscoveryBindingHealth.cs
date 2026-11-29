namespace Wafish.Plugin.ServiceDiscovery;

/// <summary>
/// One binding's discovery freshness and retry status. Failure details contain no provider credentials.
/// </summary>
/// <param name="ClusterId">The configured ID of the destination cluster.</param>
/// <param name="LastSuccessAt">The last success at included in this service discovery binding health.</param>
/// <param name="StaleAgeSeconds">The stale age in seconds.</param>
/// <param name="ConsecutiveFailures">The consecutive failures included in this service discovery binding health.</param>
/// <param name="LastFailureType">The last failure type included in this service discovery binding health.</param>
/// <param name="Stale">The stale included in this service discovery binding health.</param>
/// <param name="TrafficRejected">The traffic rejected included in this service discovery binding health.</param>
/// <param name="NextRefreshSeconds">The next refresh in seconds.</param>
public sealed record ServiceDiscoveryBindingHealth(
    string ClusterId, DateTimeOffset? LastSuccessAt, double StaleAgeSeconds,
    int ConsecutiveFailures, string? LastFailureType, bool Stale, bool TrafficRejected, double NextRefreshSeconds);

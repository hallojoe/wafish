using Wafish.Dashboard.Infrastructure;

namespace Wafish.Dashboard.Infrastructure.Alert;

/// <summary>
/// Abstraction for emitting gateway alert events (WAF blocks, circuit breaker trips, rate limits, config changes, ...).
/// Allows components to fire alerts without depending on a specific sink (webhook, log, dashboard).
/// </summary>
public interface IGatewayAlertService
{
    /// <summary>
    /// Send an alert when a circuit breaker opens.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    void AlertCircuitBreakerOpen(string clusterId, string? destinationId = null);

    /// <summary>
    /// Send an alert when all retry attempts are exhausted.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="attempts">The attempts used for gateway alert.</param>
    /// <param name="statusCode">The HTTP status code for the response.</param>
    void AlertRetryExhausted(string clusterId, string routeId, int attempts, int statusCode);

    /// <summary>
    /// Send an alert when WAF blocks a request.
    /// </summary>
    /// <param name="clientIp">The client IP used for gateway alert.</param>
    /// <param name="blockReason">The block reason used for gateway alert.</param>
    /// <param name="uri">The optional URI for this operation.</param>
    void AlertWafBlock(string clientIp, string blockReason, string? uri = null);

    /// <summary>
    /// Send an alert when a proxy error occurs.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="destinationId">The ID of the destination within its cluster.</param>
    /// <param name="errorMessage">The error message used for gateway alert.</param>
    /// <param name="stackTrace">The optional stack trace for this operation.</param>
    void AlertProxyError(string clusterId, string? destinationId, string errorMessage, string? stackTrace = null);

    /// <summary>
    /// Send an alert when rate limit is exceeded.
    /// </summary>
    /// <param name="clientIp">The client IP used for gateway alert.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    void AlertRateLimitExceeded(string clientIp, string? routeId = null);

    /// <summary>
    /// Send a custom alert with arbitrary type, title and message.
    /// </summary>
    /// <param name="alertType">The alert type used for gateway alert.</param>
    /// <param name="title">The title used for gateway alert.</param>
    /// <param name="message">The diagnostic or user-facing text to report.</param>
    /// <param name="severity">The severity used for gateway alert.</param>
    void AlertCustom(string alertType, string title, string message, string severity = "Info");
}

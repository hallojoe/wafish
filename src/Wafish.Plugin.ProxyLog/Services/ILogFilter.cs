using Microsoft.AspNetCore.Http;

namespace Wafish.Plugin.ProxyLog.Services;

/// <summary>
/// Determines whether a request should be skipped from logging entirely
/// (Dashboard, gRPC, static files) and whether a route passes filtering rules
/// (min log level, errors-only, sampling).
/// </summary>
public interface ILogFilter
{
    /// <summary>
    /// Returns <c>true</c> if the request should be completely skipped from logging
    /// (Dashboard paths, gRPC, static files).
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    bool IsSkippedRequest(HttpContext context);

    /// <summary>
    /// Returns <c>true</c> if the response passes all filtering rules
    /// (min log level, errors-only, sampling).
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    bool ShouldLog(HttpContext context, string? routeId);
}

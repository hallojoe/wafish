using Wafish.Infrastructure.Middleware;
using Wafish.Dashboard.Infrastructure.Deployment;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Wafish.Dashboard.Infrastructure.Middleware;

/// <summary>
/// Routes incoming requests based on the local port they arrived on.
/// Uses <see cref="EndpointRoleResolver"/> to determine the role of each port.
/// When only one endpoint is configured, acts as a pass-through (AllInOne).
/// When multiple endpoints are configured, enforces role-based routing.
/// </summary>
public class EndpointRouterMiddleware
{
    private readonly RequestDelegate _next;
    private readonly EndpointRoleResolver _resolver;
    private readonly DeploymentOptions _options;
    private readonly ILogger<EndpointRouterMiddleware> _logger;
    private readonly string _dashPrefix;
    private readonly string[] _additionalPrefixes;

    private const string SignalRPrefix = "/hubs/";

    /// <summary>
    /// Creates an instance of <see cref="EndpointRouterMiddleware"/> with the supplied inputs.
    /// </summary>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    /// <param name="resolver">The resolver used for endpoint router.</param>
    /// <param name="options">The options that supply settings for endpoint router.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="dashOptions">The options that supply settings for endpoint router.</param>
    public EndpointRouterMiddleware(
        RequestDelegate next,
        EndpointRoleResolver resolver,
        IOptions<DeploymentOptions> options,
        ILogger<EndpointRouterMiddleware> logger,
        IOptions<GatewayMiddlewareOptions> dashOptions)
    {
        _next = next;
        _resolver = resolver;
        _options = options.Value;
        _logger = logger;
        _dashPrefix = "/" + dashOptions.Value.RoutePrefix.Trim('/');
        _additionalPrefixes = dashOptions.Value.AdditionalAdministrationPrefixes.Select(p => "/" + p.Trim('/')).ToArray();
    }

    /// <summary>
    /// Applies endpoint router rules to the current request and continues the pipeline when allowed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        // Use the resolver's endpoint count as the authoritative signal.
        // When only one endpoint exists, all traffic is AllInOne (pass-through).
        // When 2+ endpoints exist, enforce role-based routing.
        var allEndpoints = _resolver.GetAll().ToList();
        if (allEndpoints.Count <= 1)
        {
            await _next(context);
            return;
        }

        var path = context.Request.Path.Value ?? "/";

        // ProxyOnly / DashboardOnly modes
        if (_options.Mode == DeploymentMode.ProxyOnly)
        {
            if (IsDashboardPath(path))
            {
                await Reject(context);
                return;
            }
            await _next(context);
            return;
        }
        if (_options.Mode == DeploymentMode.DashboardOnly)
        {
            if (!IsDashboardPath(path) && !IsControlPlaneApiPath(path))
            {
                await Reject(context);
                return;
            }
            await _next(context);
            return;
        }

        // Split mode: route by LocalPort + Role
        var localPort = context.Connection.LocalPort;
        var roleMap = _resolver.GetByPort(localPort);
        if (roleMap == null)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("Rejecting {Path} on port {Port}: no role mapping found", path, localPort);
            }
            await Reject(context);
            return;
        }

        bool allowed = roleMap.Role switch
        {
            "All" => true,
            "Health" => IsHealthPath(path),
            "Admin" => path.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase),
            "Dashboard" => IsDashboardPath(path) || IsControlPlaneApiPath(path),
            "Proxy" => !IsDashboardPath(path),
            _ => true
        };

        if (!allowed)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("Rejecting {Path} on port {Port} (role={Role})", path, localPort, roleMap.Role);
            }
            await Reject(context);
            return;
        }

        await _next(context);
    }

    /// <summary>
    /// Tests for the dashboard path condition.
    /// </summary>
    /// <param name="path">The path used for endpoint router.</param>
    private bool IsDashboardPath(string path) =>
        // Segment-boundary match: "/wafish" or "/wafish/...", so unrelated paths like
        // the gRPC service path "/wafish.v1.GatewayRegistry/..." are not captured.
        _additionalPrefixes.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)) ||
        string.Equals(path, _dashPrefix, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(_dashPrefix + "/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(SignalRPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Core gateway control-plane APIs (route register/unregister/heartbeat/batch).
    /// These are served by <c>GatewayConfigController</c> at <c>/api/gateway/*</c>
    /// and must be reachable on the Dashboard port for client auto-registration.
    /// </summary>
    /// <param name="path">The path used for endpoint router.</param>
    private static bool IsControlPlaneApiPath(string path) =>
        path.StartsWith("/api/gateway", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Tests for the health path condition.
    /// </summary>
    /// <param name="path">The path used for endpoint router.</param>
    private bool IsHealthPath(string path) =>
        path.Equals(_options.HealthCheck.Path, StringComparison.OrdinalIgnoreCase) ||
        path.Equals(_options.HealthCheck.ReadyPath, StringComparison.OrdinalIgnoreCase) ||
        path.Equals(_options.HealthCheck.LivePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Rejects the supplied endpoint router.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    private static async Task Reject(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            error = "Not Found",
            message = "The requested resource is not available on this endpoint."
        }, cancellationToken: context.RequestAborted);
    }
}

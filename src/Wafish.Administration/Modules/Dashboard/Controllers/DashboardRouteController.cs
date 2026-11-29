using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Microsoft.AspNetCore.Mvc;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Route configuration endpoints.
/// </summary>
public class DashboardRouteController : Controller
{
    private readonly IDashboardRouteQueryService _routeQuery;

    /// <summary>
    /// Creates an instance of <see cref="DashboardRouteController"/> with the supplied inputs.
    /// </summary>
    /// <param name="routeQuery">The route query used for dashboard route.</param>
    public DashboardRouteController(IDashboardRouteQueryService routeQuery)
    {
        _routeQuery = routeQuery;
    }

    /// <summary>
    /// Route configuration.
    /// </summary>
    [HttpGet("api/routes")]
    public IActionResult GetRoutes()
    {
        var routes = _routeQuery.GetRoutes();
        return Json(new { code = 200, data = routes });
    }
}

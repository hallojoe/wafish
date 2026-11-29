using Microsoft.AspNetCore.Mvc;
using Wafish.Plugin.Metrics;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Exposes latency measurements for the administration dashboard.
/// </summary>
/// <param name="metrics">The store that maintains plugin metric data.</param>
[ApiController]
[Route("api/metrics/latency")]
public sealed class LatencyMetricsController(PluginMetricStore metrics) : ControllerBase
{
    /// <summary>
    /// Returns the available latency metrics data for the HTTP request.
    /// </summary>
    [HttpGet]
    public IActionResult Get() => Ok(new { code = 200, data = new { unit = "s", routes = metrics.GetRoutes(), clusters = metrics.GetClusters() } });
}

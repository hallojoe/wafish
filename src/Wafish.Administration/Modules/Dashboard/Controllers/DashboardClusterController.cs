using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Microsoft.AspNetCore.Mvc;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Cluster status and configuration endpoints.
/// </summary>
public class DashboardClusterController : Controller
{
    private readonly IDashboardClusterQueryService _clusterQuery;

    /// <summary>
    /// Creates an instance of <see cref="DashboardClusterController"/> with the supplied inputs.
    /// </summary>
    /// <param name="clusterQuery">The cluster query used for dashboard cluster.</param>
    public DashboardClusterController(IDashboardClusterQueryService clusterQuery)
    {
        _clusterQuery = clusterQuery;
    }

    /// <summary>
    /// Cluster status and config.
    /// </summary>
    [HttpGet("api/clusters")]
    public IActionResult GetClusters()
    {
        var clusters = _clusterQuery.GetClusters();
        return Json(new { code = 200, data = clusters });
    }
}

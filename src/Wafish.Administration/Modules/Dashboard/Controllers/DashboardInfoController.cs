using Wafish.Dashboard.Modules.Dashboard.Services;
using Microsoft.AspNetCore.Mvc;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Gateway basic info endpoint.
/// </summary>
public class DashboardInfoController : Controller
{
    private readonly IDashboardInfoQueryService _infoQuery;

    /// <summary>
    /// Creates an instance of <see cref="DashboardInfoController"/> with the supplied inputs.
    /// </summary>
    /// <param name="infoQuery">The info query used for dashboard info.</param>
    public DashboardInfoController(IDashboardInfoQueryService infoQuery)
    {
        _infoQuery = infoQuery;
    }

    /// <summary>
    /// Gateway basic info.
    /// </summary>
    [HttpGet("api/info")]
    public IActionResult GetInfo()
    {
        var info = _infoQuery.GetInfo();
        return Json(new { code = 200, data = info });
    }
}

using Microsoft.AspNetCore.Mvc;
using Wafish.Dashboard.Infrastructure.Plugin;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Reports domain generations and requests delaying plugin shutdown.
/// </summary>
/// <param name="diagnostics">The diagnostics included in this plugin diagnostics.</param>
[ApiController]
[Route("api/plugins/drain")]
public sealed class PluginDiagnosticsController(IPluginDrainDiagnostics diagnostics) : ControllerBase
{
    /// <summary>
    /// Returns the available plugin diagnostics data for the HTTP request.
    /// </summary>
    [HttpGet]
    public IActionResult Get() => Ok(new { code = 200, data = diagnostics.GetDrainSnapshot() });
}

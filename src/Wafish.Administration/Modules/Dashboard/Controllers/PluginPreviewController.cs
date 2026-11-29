using Microsoft.AspNetCore.Mvc;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Dashboard.Infrastructure.Plugin;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Candidate plugin IDs to inspect without activation.
/// </summary>
/// <param name="EnabledPluginIds">The enabled plugin IDs included in this plugin preview request.</param>
public sealed record PluginPreviewRequest(IReadOnlyList<string> EnabledPluginIds);

/// <summary>
/// Reports candidate health and resource requirements without replacing the active domain.
/// </summary>
/// <param name="previews">The service that provides i plugin activation preview operations.</param>
[ApiController]
[Route("api/plugins/preview")]
[DashboardPermission(DashboardPermission.PluginManagement)]
public sealed class PluginPreviewController(IPluginActivationPreviewService previews) : ControllerBase
{
    /// <summary>
    /// Shows the result of plugin preview without applying changes.
    /// </summary>
    /// <param name="request">The request used for plugin preview.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    [HttpPost]
    [RequestSizeLimit(128 * 1024)]
    public async Task<IActionResult> Preview(PluginPreviewRequest request, CancellationToken cancellationToken)
    {
        if (request.EnabledPluginIds is null)
        {
            return BadRequest(new { message = "EnabledPluginIds is required." });
        }

        var result = await previews.PreviewAsync(request.EnabledPluginIds, cancellationToken);
        return StatusCode(result.Ready ? 200 : 400, result);
    }
}

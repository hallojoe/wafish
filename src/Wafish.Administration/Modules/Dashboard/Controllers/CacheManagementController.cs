using Microsoft.AspNetCore.Mvc;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Plugin.Cache;
using Wafish.Services;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Optional route and tag selectors. Supplying both selects their intersection.
/// </summary>
/// <param name="RouteId">The configured ID of the gateway route.</param>
/// <param name="Tag">The optional tag for this operation.</param>
public sealed record CachePurgeRequest(string? RouteId = null, string? Tag = null);

/// <summary>
/// Exposes administration operations for viewing and invalidating cached responses.
/// </summary>
/// <param name="cache">The store that maintains response cache data.</param>
/// <param name="audit">The audit included in this cache management.</param>
[ApiController]
[Route("api/cache/purge")]
[DashboardPermission(DashboardPermission.PluginManagement)]
public sealed class CacheManagementController(ResponseCacheStore cache, IConfigChangeAuditLog audit) : ControllerBase
{
    /// <summary>
    /// Handles purge cache management.
    /// </summary>
    /// <param name="request">The request used for cache management.</param>
    [HttpPost]
    [RequestSizeLimit(4096)]
    public IActionResult Purge(CachePurgeRequest request)
    {
        try
        {
            var removed = cache.Purge(request.RouteId, request.Tag);
            audit.RecordSuccess("CachePurge", "response-cache", DashboardPermissionService.Actor(HttpContext), after: new { request.RouteId, request.Tag, removed });
            return Ok(new { code = 200, data = new { removed } });
        }
        catch (ArgumentException error)
        {
            return BadRequest(new { code = 400, message = error.Message });
        }
    }
}

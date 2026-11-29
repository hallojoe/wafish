using System.Text.Json;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Wafish.Models;
using Wafish.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Dashboard.Modules.GatewayConfig.Controllers;

/// <summary>
/// Route CRUD operations — save, delete, rename.
/// </summary>
[Route("api/config")]
[ApiController]
[Filters.ConfigurationMutation]
public class RouteConfigController : ConfigControllerBase
{
    private readonly ILogger<RouteConfigController> _logger;
    private readonly IGatewayIdentityService _identityService;

    /// <summary>
    /// Creates an instance of <see cref="RouteConfigController"/> with the supplied inputs.
    /// </summary>
    /// <param name="persistenceService">The persistence service used for route config.</param>
    /// <param name="dynamicConfig">The dynamic config used for route config.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="memoryCache">The memory cache used for route config.</param>
    /// <param name="identityService">The identity service used for route config.</param>
    /// <param name="snapshotScheduler">The snapshot scheduler used for route config.</param>
    /// <param name="configHistoryOptions">The options that supply settings for route config.</param>
    public RouteConfigController(
        IConfigPersistenceService persistenceService,
        IDynamicYarpConfigService dynamicConfig,
        ILogger<RouteConfigController> logger,
        IMemoryCache memoryCache,
        IGatewayIdentityService identityService,
        IConfigSnapshotScheduler snapshotScheduler,
        IOptionsMonitor<ConfigHistoryOptions> configHistoryOptions)
        : base(persistenceService, dynamicConfig, memoryCache, snapshotScheduler, configHistoryOptions)
    {
        _logger = logger;
        _identityService = identityService;
    }

    /// <summary>
    /// Save or update a single route from a full native YARP route config.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="config">The config to persist.</param>
    [HttpPut("routes/{routeId}")]
    public async Task<IActionResult> SaveRoute(string routeId, [FromBody] JsonElement config)
    {
        try
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Save route requested: {RouteId}", routeId);
            }

            RouteConfig? route;

            try
            {
                route = Serialization.YarpJsonConfig.DeserializeRoute(config);
            }
            catch (Exception parseEx)
            {
                return BadRequest(new { code = 400, message = "Invalid route configuration: " + parseEx.Message });
            }

            if (route == null)
            {
                return BadRequest(new { code = 400, message = "Route configuration is required" });
            }

            route = route with { RouteId = routeId };

            if (route.Match == null || (string.IsNullOrWhiteSpace(route.Match.Path) && (route.Match.Hosts == null || route.Match.Hosts.Count == 0)))
            {
                return BadRequest(new { code = 400, message = "Match.Path or Match.Hosts is required" });
            }

            var implicitCluster = string.IsNullOrWhiteSpace(route.ClusterId) ? null : BuildImplicitCluster(route.ClusterId, config);

            await SnapshotLowRiskMutationAsync($"After route '{routeId}' saved via dashboard");

            var result = implicitCluster is null
                ? await DynamicConfig.TryAddRouteConfig(route, "dashboard", "dashboard-user")
                : await DynamicConfig.ImportBatchAsync([implicitCluster], [route], "dashboard", "dashboard-user");

            if (result.Success)
            {
                InvalidateQueryCaches();
            }

            return result.Success
                ? Ok(new { code = 200, status = result.Status, activeVersion = result.ActiveVersion, persistedVersion = result.PersistedVersion, message = result.Message, routeId = routeId })
                : result.ToHttpResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save route: {RouteId}", routeId);
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Save failed", ex) });
        }
    }

    /// <summary>
    /// Enable or disable a route. Disabled routes are retained but excluded from forwarding.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="body">The body used for route config.</param>
    [HttpPut("routes/{routeId}/enabled")]
    public async Task<IActionResult> SetRouteEnabled(string routeId, [FromBody] JsonElement body)
    {
        try
        {
            if (!body.TryGetProperty("enabled", out var enabledProp))
            {
                return BadRequest(new { code = 400, message = "enabled is required" });
            }

            var enabled = enabledProp.GetBoolean();
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Set route {RouteId} enabled={Enabled}", routeId, enabled);
            }

            await SnapshotLowRiskMutationAsync($"Before route '{routeId}' {(enabled ? "enabled" : "disabled")} via dashboard");

            var result = await DynamicConfig.TrySetRouteEnabled(routeId, enabled, "dashboard-user");

            if (result.Success)
            {
                InvalidateQueryCaches();
            }

            return result.Success
                ? Ok(new { code = 200, status = result.Status, activeVersion = result.ActiveVersion, persistedVersion = result.PersistedVersion, message = result.Message, routeId = routeId, enabled = enabled })
                : result.ToHttpResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set route enabled: {RouteId}", routeId);
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Toggle failed", ex) });
        }
    }

    /// <summary>
    /// Delete a route.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="removeOrphanedCluster">The remove orphaned cluster used for route config.</param>
    [HttpDelete("routes/{routeId}")]
    public async Task<IActionResult> DeleteRoute(string routeId, [FromQuery] bool removeOrphanedCluster = false)
    {
        try
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Delete route requested: {RouteId}", routeId);
            }

            await PersistenceService.SaveSnapshotAsync($"Before route '{routeId}' deleted via dashboard", GetClientIp());

            var result = await DynamicConfig.TryRemoveRoute(routeId, null, removeOrphanedCluster);

            if (result.Success)
            {
                InvalidateQueryCaches();
            }

            return result.Success
                ? Ok(new { code = 200, status = result.Status, activeVersion = result.ActiveVersion, persistedVersion = result.PersistedVersion, message = result.Message, routeId = routeId })
                : result.ToHttpResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete route: {RouteId}", routeId);
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Delete failed", ex) });
        }
    }

    /// <summary>
    /// Rename a route atomically.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="config">The config used for route config.</param>
    [HttpPut("routes/{routeId}/rename")]
    public async Task<IActionResult> RenameRoute(string routeId, [FromBody] JsonElement config)
    {
        try
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Rename route requested: {OldRouteId}", routeId);
            }

            string? newRouteId = null;
            if (config.TryGetProperty("newRouteId", out var newIdProp))
            {
                newRouteId = newIdProp.GetString();
            }
            else if (config.TryGetProperty("routeId", out var ridProp))
            {
                newRouteId = ridProp.GetString();
            }

            if (string.IsNullOrWhiteSpace(newRouteId))
            {
                return BadRequest(new { code = 400, message = "newRouteId is required" });
            }

            if (string.Equals(routeId, newRouteId, StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { code = 400, message = "New route ID is the same as the old one" });
            }

            string? matchPath = null;
            string? clusterId = null;
            int? order = null;
            List<Dictionary<string, string>>? transforms = null;

            if (config.TryGetProperty("matchPath", out var mp) || config.TryGetProperty("MatchPath", out mp))
            {
                matchPath = mp.GetString();
            }

            if (config.TryGetProperty("clusterId", out var ci) || config.TryGetProperty("ClusterId", out ci))
            {
                clusterId = ci.GetString();
            }

            if (config.TryGetProperty("order", out var o) || config.TryGetProperty("Order", out o))
            {
                order = o.GetInt32();
            }

            if (config.TryGetProperty("transforms", out var t) || config.TryGetProperty("Transforms", out t))
            {
                transforms = t.Deserialize<List<Dictionary<string, string>>>();
            }

            var request = new RegisterRouteRequest
            {
                RouteName = newRouteId,
                ClusterName = clusterId ?? string.Empty,
                MatchPath = matchPath ?? string.Empty,
                Order = order,
                Transforms = transforms
            };

            var result = await _identityService.RenameRouteAsync(
                routeId, newRouteId, request,
                clientIp: GetClientIp(), operatorName: "dashboard-user",
                ct: HttpContext.RequestAborted);

            if (result.Success)
            {
                InvalidateQueryCaches();
            }

            return result.Success
                ? Ok(new { code = 200, status = result.Status, activeVersion = result.ActiveVersion, persistedVersion = result.PersistedVersion, message = result.Message, routeId = newRouteId })
                : result.ToHttpResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to rename route: {RouteId}", routeId);
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Rename failed", ex) });
        }
    }

    /// <summary>
    /// Batch delete routes in one atomic operation. Optionally removes clusters
    /// left orphaned by the deletion.
    /// </summary>
    /// <param name="request">The request used for route config.</param>
    [HttpPost("routes/batch-delete")]
    public async Task<IActionResult> BatchDeleteRoutes([FromBody] BatchDeleteRoutesRequest request)
    {
        if (request is null || request.RouteIds is null || request.RouteIds.Count == 0)
        {
            return BadRequest(new { code = 400, message = "routeIds is required and must be non-empty" });
        }

        try
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Batch delete {Count} route(s) requested", request.RouteIds.Count);
            }
            await PersistenceService.SaveSnapshotAsync($"Before batch delete {request.RouteIds.Count} route(s) via dashboard", GetClientIp());

            var result = await DynamicConfig.BatchDeleteRoutesAsync(request.RouteIds, request.RemoveOrphanedClusters, "dashboard-user");
            if (result.Succeeded > 0)
            {
                InvalidateQueryCaches();
            }

            return StatusCode(ConfigurationUpdateHttp.StatusCode(result.Status), new
            {
                code = ConfigurationUpdateHttp.StatusCode(result.Status),
                status = result.Status,
                activeVersion = result.ActiveVersion,
                persistedVersion = result.PersistedVersion,
                message = result.Message,
                data = new
                {
                    succeeded = result.Succeeded,
                    failed = result.Failed,
                    total = result.Total,
                    items = result.Items
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch delete routes");
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Batch delete failed", ex) });
        }
    }

    /// <summary>
    /// Batch enable or disable routes in one atomic operation.
    /// </summary>
    /// <param name="request">The request used for route config.</param>
    [HttpPost("routes/batch-enabled")]
    public async Task<IActionResult> BatchSetRoutesEnabled([FromBody] BatchSetRoutesEnabledRequest request)
    {
        if (request is null || request.RouteIds is null || request.RouteIds.Count == 0)
        {
            return BadRequest(new { code = 400, message = "routeIds is required and must be non-empty" });
        }

        try
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Batch {Action} {Count} route(s) requested", request.Enabled ? "enable" : "disable", request.RouteIds.Count);
            }
            await SnapshotLowRiskMutationAsync($"Before batch {(request.Enabled ? "enable" : "disable")} {request.RouteIds.Count} route(s) via dashboard");

            var result = await DynamicConfig.BatchSetRoutesEnabledAsync(request.RouteIds, request.Enabled, "dashboard-user");
            if (result.Succeeded > 0)
            {
                InvalidateQueryCaches();
            }

            return StatusCode(ConfigurationUpdateHttp.StatusCode(result.Status), new
            {
                code = ConfigurationUpdateHttp.StatusCode(result.Status),
                status = result.Status,
                activeVersion = result.ActiveVersion,
                persistedVersion = result.PersistedVersion,
                message = result.Message,
                data = new
                {
                    succeeded = result.Succeeded,
                    failed = result.Failed,
                    total = result.Total,
                    items = result.Items
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch set routes enabled");
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Batch toggle failed", ex) });
        }
    }
}

/// <summary>
/// Request body for batch deleting routes.
/// </summary>
public sealed class BatchDeleteRoutesRequest
{
    /// <summary>
    /// Route ids to delete.
    /// </summary>
    public List<string> RouteIds { get; set; } = new();
    /// <summary>
    /// Whether to also delete clusters left orphaned by the removed routes.
    /// </summary>
    public bool RemoveOrphanedClusters { get; set; } = false;
}

/// <summary>
/// Request body for batch enabling/disabling routes.
/// </summary>
public sealed class BatchSetRoutesEnabledRequest
{
    /// <summary>
    /// Route ids to update.
    /// </summary>
    public List<string> RouteIds { get; set; } = new();
    /// <summary>
    /// True to enable, false to disable.
    /// </summary>
    [System.Text.Json.Serialization.JsonRequired]
    public bool Enabled { get; set; }
}

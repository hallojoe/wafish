using Wafish.Models;
using System.Text.Json;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Modules.GatewayConfig.Models;
using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Wafish.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Wafish.Dashboard.Modules.GatewayConfig.Controllers;

/// <summary>
/// Configuration history, export/import, snapshot, rollback, diff, and validation endpoints.
/// </summary>
[Route("api/config")]
[ApiController]
public class ConfigHistoryController : ConfigControllerBase
{
    private readonly ILogger<ConfigHistoryController> _logger;
    private readonly IConfigDiffService _diffService;

    /// <summary>
    /// Creates an instance of <see cref="ConfigHistoryController"/> with the supplied inputs.
    /// </summary>
    /// <param name="persistenceService">The persistence service used for config history.</param>
    /// <param name="dynamicConfig">The dynamic config used for config history.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="memoryCache">The memory cache used for config history.</param>
    /// <param name="snapshotScheduler">The snapshot scheduler used for config history.</param>
    /// <param name="configHistoryOptions">The options that supply settings for config history.</param>
    /// <param name="diffService">The diff service used for config history.</param>
    public ConfigHistoryController(
        IConfigPersistenceService persistenceService,
        IDynamicYarpConfigService dynamicConfig,
        ILogger<ConfigHistoryController> logger,
        IMemoryCache memoryCache,
        IConfigSnapshotScheduler snapshotScheduler,
        IOptionsMonitor<ConfigHistoryOptions> configHistoryOptions,
        IConfigDiffService diffService)
        : base(persistenceService, dynamicConfig, memoryCache, snapshotScheduler, configHistoryOptions)
    {
        _logger = logger;
        _diffService = diffService;
    }

    #region Export / Import

    /// <summary>
    /// Export full configuration in standard YARP format.
    /// </summary>
    [HttpGet("export")]
    public async Task<IActionResult> ExportConfig()
    {
        try
        {
            var config = await PersistenceService.ExportFullConfigAsync();

            return Ok(new
            {
                code = 200,
                data = config,
                format = "yarp-standard",
                exportedAt = DateTime.Now
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export configuration");
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Export failed", ex) });
        }
    }

    /// <summary>
    /// Import full configuration from standard YARP format.
    /// </summary>
    /// <param name="config">The config used for config history.</param>
    [HttpPost("import")]
    [Filters.ConfigurationMutation]
    public async Task<IActionResult> ImportConfig([FromBody] JsonElement config)
    {
        try
        {
            var validationResult = PersistenceService.ValidateConfig(config);
            if (!validationResult.Valid)
            {
                return BadRequest(new
                {
                    code = 400,
                    message = "Invalid configuration format",
                    errors = validationResult.Errors
                });
            }

            var importResult = await PersistenceService.ImportFullConfigAsync(config, GetClientIp());

            if (importResult.Success)
            {
                InvalidateQueryCaches();
            }

            return importResult.Success
                ? Ok(new
                {
                    code = 200,
                    message = importResult.Message ?? "Configuration imported successfully",
                    data = importResult
                })
                : StatusCode(ConfigurationUpdateHttp.StatusCode(importResult.Status), new
                {
                    code = ConfigurationUpdateHttp.StatusCode(importResult.Status),
                    message = importResult.Message ?? "Failed to import configuration",
                    data = importResult
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import configuration");
            return BadRequest(new { code = 400, message = SafeErrorMessages.Create(HttpContext, "Import failed", ex) });
        }
    }

    #endregion

    #region History

    /// <summary>
    /// Get configuration history snapshots.
    /// </summary>
    /// <param name="page">The page used for config history.</param>
    /// <param name="pageSize">The page size used for config history.</param>
    /// <param name="q">The optional q for this operation.</param>
    /// <param name="changeType">The optional change type for this operation.</param>
    [HttpGet("history")]
    public async Task<IActionResult> GetConfigHistory(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string? q = null,
        [FromQuery] string? changeType = null)
    {
        try
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);

            var history = (await PersistenceService.GetHistoryAsync())
                .OrderByDescending(s => s.Timestamp)
                .ToList();

            var latestVersionId = history.FirstOrDefault()?.VersionId;
            var allItems = history.Select(s =>
            {
                var routeCount = _diffService.ParseSnapshotRoutes(s.Config).Count;
                var clusterCount = _diffService.ParseSnapshotClusters(s.Config).Count;
                var resolvedChangeType = _diffService.ResolveHistoryChangeType(s.Description);
                return new
                {
                    s.VersionId,
                    s.Timestamp,
                    s.Description,
                    s.ClientIp,
                    RouteCount = routeCount,
                    ClusterCount = clusterCount,
                    TotalItems = routeCount + clusterCount,
                    ConfigSize = s.Config.ValueKind == JsonValueKind.Undefined ? 0 : s.Config.GetRawText().Length,
                    IsLatest = string.Equals(s.VersionId, latestVersionId, StringComparison.OrdinalIgnoreCase),
                    ChangeType = resolvedChangeType
                };
            });

            if (!string.IsNullOrWhiteSpace(q))
            {
                allItems = allItems.Where(s =>
                    (s.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    s.VersionId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (s.ClientIp?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            if (!string.IsNullOrWhiteSpace(changeType))
            {
                allItems = allItems.Where(s => string.Equals(s.ChangeType, changeType, StringComparison.OrdinalIgnoreCase));
            }

            var total = allItems.Count();
            var result = allItems
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            return Ok(new
            {
                code = 200,
                data = result,
                count = result.Count,
                pagination = new
                {
                    page,
                    pageSize,
                    total,
                    totalPages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize)
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get configuration history");
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Failed to get history", ex) });
        }
    }

    /// <summary>
    /// Clear all configuration history snapshots.
    /// </summary>
    [HttpDelete("history")]
    public async Task<IActionResult> ClearConfigHistory()
    {
        try
        {
            await PersistenceService.ClearHistoryAsync();
            return Ok(new { code = 200, message = "Configuration history cleared" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear configuration history");
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Failed to clear history", ex) });
        }
    }

    #endregion

    #region Rollback

    /// <summary>
    /// Rollback configuration to a specific version.
    /// </summary>
    /// <param name="versionId">The version ID used for config history.</param>
    [HttpPost("rollback/{versionId}")]
    [Filters.ConfigurationMutation]
    public async Task<IActionResult> RollbackConfig(string versionId)
    {
        try
        {
            var success = await PersistenceService.RollbackAsync(versionId, GetClientIp());

            if (success)
            {
                InvalidateQueryCaches();
            }

            return success
                ? Ok(new { code = 200, message = $"Rolled back to version: {versionId}" })
                : BadRequest(new { code = 400, message = $"Version not found: {versionId}" });
        }
        catch (ConfigurationUpdateException ex)
        {
            return ex.Result.ToHttpResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to rollback to version: {VersionId}", versionId);
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Rollback failed", ex) });
        }
    }

    // ── Snapshot ──

    /// <summary>
    /// Create a manual configuration snapshot.
    /// </summary>
    /// <param name="request">The request used for config history.</param>
    [HttpPost("snapshot")]
    public async Task<IActionResult> CreateSnapshot([FromBody] SnapshotRequest? request)
    {
        try
        {
            var description = request?.Description ?? "Manual snapshot";
            var snapshot = await PersistenceService.SaveSnapshotAsync(description, GetClientIp());
            return Ok(new { code = 200, data = new { snapshot.VersionId, snapshot.Description, snapshot.Timestamp } });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create snapshot");
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Snapshot failed", ex) });
        }
    }

    /// <summary>
    /// Gets runtime metrics for the asynchronous configuration snapshot queue.
    /// </summary>
    [HttpGet("snapshot/metrics")]
    public IActionResult GetSnapshotMetrics()
    {
        var metrics = SnapshotScheduler.GetMetrics();
        var options = ConfigHistoryOptions.CurrentValue;
        return Ok(new
        {
            code = 200,
            data = new
            {
                metrics.QueueLength,
                metrics.EnqueuedCount,
                metrics.ProcessedCount,
                metrics.FailedCount,
                metrics.DroppedCount,
                options.AutoSnapshotBeforeMutation,
                options.AsyncSnapshotForLowRiskMutation,
                options.MaxSnapshots,
                options.SnapshotQueueCapacity
            }
        });
    }

    #endregion

    #region Diff

    /// <summary>
    /// Diff a historical version against the current live configuration.
    /// </summary>
    /// <param name="versionId">The version ID used for config history.</param>
    [HttpGet("diff/{versionId}")]
    public async Task<IActionResult> ConfigDiff(string versionId)
    {
        try
        {
            var history = await PersistenceService.GetHistoryAsync();
            var historySnapshot = history
                .FirstOrDefault(s => string.Equals(s.VersionId, versionId, StringComparison.OrdinalIgnoreCase));

            if (historySnapshot == null)
            {
                return NotFound(new { code = 404, message = $"Version '{versionId}' not found" });
            }

            var snapshotRoutes = _diffService.ParseSnapshotRoutes(historySnapshot.Config);
            var snapshotClusters = _diffService.ParseSnapshotClusters(historySnapshot.Config);

            var currentRoutes = DynamicConfig.GetRoutes();
            var currentClusters = DynamicConfig.GetClusters();

            var routeDiffs = _diffService.BuildRouteDiffs(snapshotRoutes, currentRoutes);
            var clusterDiffs = _diffService.BuildClusterDiffs(snapshotClusters, currentClusters);

            var storedActivation = ConfigPersistenceService.ReadRouteActivation(historySnapshot.Config);
            var activation = DynamicConfig.GetDynamicConfig()!.Routes
                .Where(route => storedActivation != null && storedActivation.TryGetValue(route.Config.RouteId, out var previous) && previous != route.Enabled)
                .Select(route => new { routeId = route.Config.RouteId, before = storedActivation![route.Config.RouteId], after = route.Enabled }).ToList();
            var summary = new
            {
                versionId,
                description = historySnapshot.Description,
                timestamp = historySnapshot.Timestamp,
                routesChanged = routeDiffs.Count,
                clustersChanged = clusterDiffs.Count,
                activationChanged = activation.Count,
                totalChanges = routeDiffs.Count + clusterDiffs.Count + activation.Count
            };

            return Ok(new
            {
                code = 200,
                data = new { summary, routes = routeDiffs, clusters = clusterDiffs, activation }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to diff config for version: {VersionId}", versionId);
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Diff failed", ex) });
        }
    }

    // ── Validate ──

    /// <summary>
    /// Validate configuration format.
    /// </summary>
    /// <param name="config">The config to check before use.</param>
    [HttpPost("validate")]
    public IActionResult ValidateConfig([FromBody] JsonElement config)
    {
        try
        {
            var result = PersistenceService.ValidateConfig(config);
            return Ok(new { code = 200, valid = result.Valid, errors = result.Errors });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to validate configuration");
            return StatusCode(500, new { code = 500, message = SafeErrorMessages.Create(HttpContext, "Validation failed", ex) });
        }
    }

    #endregion
}

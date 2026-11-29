using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Modules.Dashboard.Models;
using Wafish.Dashboard.Modules.Dashboard.Services;
using Wafish.Plugin.ProxyLog.Models;
using Wafish.Plugin.ProxyLog.Services;
using Wafish.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Proxy log query, history, detail, and settings endpoints.
/// </summary>
public class DashboardLogController : Controller
{
    private readonly IDashboardLogQueryService _logQuery;
    private readonly IProxyLogPersistenceService _persistenceService;
    private readonly LogSettingsService _logSettings;
    private readonly DashboardOptions _options;

    /// <summary>
    /// Creates an instance of <see cref="DashboardLogController"/> with the supplied inputs.
    /// </summary>
    /// <param name="logQuery">The log query used for dashboard log.</param>
    /// <param name="persistenceService">The persistence service used for dashboard log.</param>
    /// <param name="logSettings">The log settings used for dashboard log.</param>
    /// <param name="dashboardOptions">The options that supply settings for dashboard log.</param>
    public DashboardLogController(
        IDashboardLogQueryService logQuery,
        IProxyLogPersistenceService persistenceService,
        LogSettingsService logSettings,
        IOptions<DashboardOptions> dashboardOptions)
    {
        _logQuery = logQuery;
        _persistenceService = persistenceService;
        _logSettings = logSettings;
        _options = dashboardOptions.Value;
    }

    /// <summary>
    /// Recent YARP proxy logs.
    /// </summary>
    /// <param name="count">The count used for dashboard log.</param>
    /// <param name="page">The optional page for this operation.</param>
    /// <param name="pageSize">The optional page size for this operation.</param>
    [HttpGet("api/logs")]
    public IActionResult GetLogs([FromQuery] int count = 100, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        var snapshot = page.HasValue || pageSize.HasValue
            ? _logQuery.GetLogsPage(page ?? 1, pageSize ?? count)
            : _logQuery.GetLogs(count);
        return Json(new { code = 200, data = snapshot });
    }

    /// <summary>
    /// Clear all logs.
    /// </summary>
    [HttpDelete("api/logs")]
    public IActionResult ClearLogs()
    {
        _logQuery.ClearLogs();
        return Json(new { code = 200, message = "Logs cleared" });
    }

    /// <summary>
    /// Historical log metadata from SQLite (paginated, filtered).
    /// </summary>
    /// <param name="request">The request used for dashboard log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [HttpGet("api/logs/history")]
    public async Task<IActionResult> GetLogHistory([FromQuery] ProxyLogSearchRequest request, CancellationToken ct)
    {
        if (!_options.ProxyLog.LogPersistenceEnabled)
        {
            return Json(new { code = 200, data = new ProxyLogSearchResult { Items = new List<ProxyLogMetaItem>(), TotalCount = 0 } });
        }

        request.PageSize = Math.Clamp(request.PageSize, 1, 200);
        request.Page = Math.Max(1, request.Page);

        try
        {
            var result = await _logQuery.GetHistoryLogsAsync(request, ct);
            return Json(new { code = 200, data = result });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { code = 400, message = ex.Message });
        }
    }

    /// <summary>
    /// Single log detail (full body/headers) from SQLite.
    /// </summary>
    /// <param name="id">The ID used for dashboard log.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [HttpGet("api/logs/detail/{id}")]
    public async Task<IActionResult> GetLogDetail(long id, CancellationToken ct)
    {
        if (!_options.ProxyLog.LogPersistenceEnabled)
        {
            return Json(new { code = 404, message = "Log persistence is not enabled" });
        }

        var detail = await _logQuery.GetLogDetailAsync(id, ct);
        if (detail == null)
        {
            return Json(new { code = 404, message = "Log entry not found" });
        }

        return Json(new { code = 200, data = detail });
    }

    /// <summary>
    /// Log persistence stats (dropped/written counts).
    /// </summary>
    [HttpGet("api/logs/stats")]
    public IActionResult GetLogStats()
    {
        return Json(new
        {
            code = 200,
            data = new
            {
                droppedCount = _persistenceService.DroppedCount,
                writtenCount = _persistenceService.WrittenCount,
                persistenceEnabled = _options.ProxyLog.LogPersistenceEnabled,
                bufferCapacity = _options.ProxyLog.LogBufferCapacity
            }
        });
    }

    /// <summary>
    /// Current hot-reloadable proxy-log settings.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    [HttpGet("api/logs/settings")]
    public async Task<IActionResult> GetLogSettings(CancellationToken ct)
    {
        var data = await _logSettings.GetSettingsAsync(ct);
        return Json(new { code = 200, data });
    }

    /// <summary>
    /// Read-only proxy-log options that require a restart to take effect.
    /// </summary>
    [HttpGet("api/logs/settings/restart-required")]
    public IActionResult GetRestartRequiredSettings()
    {
        var p = _options.ProxyLog;
        var data = new LogRestartRequiredOptions
        {
            BufferCapacity = p.LogBufferCapacity,
            EnableAsyncLogging = p.EnableAsyncLogging,
            HeaderBlacklist = p.LogHeaderBlacklist,
            QueryBlacklist = p.LogQueryBlacklist,
            JsonFieldSanitizeList = p.LogJsonFieldSanitizeList
        };
        return Json(new { code = 200, data });
    }

    /// <summary>
    /// Update proxy-log settings (hot-reloads and persists).
    /// </summary>
    /// <param name="request">The request used for dashboard log.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    [HttpPut("api/logs/settings")]
    public async Task<IActionResult> UpdateLogSettings([FromBody] LogSettingsUpdateRequest request, CancellationToken ct)
    {
        var data = await _logSettings.UpdateSettingsAsync(request, ct);
        return Json(new { code = 200, data });
    }

    /// <summary>
    /// Reset proxy-log settings to appsettings defaults.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    [HttpPut("api/logs/settings/reset")]
    public async Task<IActionResult> ResetLogSettings(CancellationToken ct)
    {
        var data = await _logSettings.ResetSettingsAsync(ct);
        return Json(new { code = 200, data });
    }
}

using Wafish.Dashboard.Infrastructure.I18n;
using Wafish.Plugins;
using Microsoft.AspNetCore.Mvc;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Exposes per-plugin resource usage statistics (memory, requests, errors, health).
/// </summary>
/// <param name="monitor">The monitor included in this plugin resources.</param>
[ApiController]
[Route("api/plugin-resources")]
public sealed class PluginResourcesController(IPluginResourceMonitor monitor) : ControllerBase
{
    /// <summary>
    /// Resolves locale using the available inputs.
    /// </summary>
    private string ResolveLocale() =>
        DashboardI18n.ResolveLocale(Request);

    /// <summary>
    /// Get resource usage for all plugins with localized display names.
    /// </summary>
    [HttpGet]
    public IActionResult GetAll()
    {
        var usage = monitor.GetAllUsage();
        var totals = monitor.GetTotals();
        var locale = ResolveLocale();
        var dict = DashboardI18n.GetDict(locale);

        var localizedItems = usage.Select(u => new
        {
            u.PluginId,
            displayName = dict.TryGetValue($"plugin.name.{u.PluginId}", out var name) ? name : u.DisplayName,
            u.Enabled,
            u.IsBuiltIn,
            u.MemoryBytes,
            u.RequestCount,
            u.ErrorCount,
            u.AverageLatencyMs,
            u.ActiveResources,
            u.TotalResources,
            u.OverallHealth,
            u.Uptime,
            u.LastUpdated,
            u.CustomStatistics
        });

        return Ok(new { items = localizedItems, totals });
    }

    /// <summary>
    /// Get resource usage for a specific plugin.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    [HttpGet("{pluginId}")]
    public IActionResult GetOne(string pluginId)
    {
        var usage = monitor.GetUsage(pluginId);
        if (usage == null)
        {
            return NotFound(new { message = $"Plugin '{pluginId}' not found" });
        }

        return Ok(usage);
    }

    /// <summary>
    /// Get aggregated totals across all plugins.
    /// </summary>
    [HttpGet("totals")]
    public IActionResult GetTotals()
    {
        return Ok(monitor.GetTotals());
    }
}

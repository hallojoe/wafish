using Microsoft.AspNetCore.Http;
using Wafish.Dashboard.Infrastructure.Auth;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Wafish.Models;
using Wafish.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Wafish.Dashboard.Modules.Dashboard.Services;

/// <summary>
/// Defines and executes Function Calling tools for the AI assistant.
/// Read tools execute automatically; write tools return a confirmation request to the frontend.
/// </summary>
public class AIFunctionService
{
    private readonly IServiceProvider _services;
    private readonly IOptions<AIOptions> _options;

    private static readonly HashSet<string> WriteTools = new()
    {
        "toggle_route", "create_route", "delete_route", "delete_cluster",
        "reset_circuit_breaker", "update_waf_config", "toggle_plugin"
    };

    /// <summary>
    /// Creates an instance of <see cref="AIFunctionService"/> with the supplied inputs.
    /// </summary>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="options">The options that supply settings for AI function.</param>
    public AIFunctionService(IServiceProvider services, IOptions<AIOptions> options)
    {
        _services = services;
        _options = options;
    }

    /// <summary>
    /// Tests for the write tool condition.
    /// </summary>
    /// <param name="toolName">The tool name used for AI function.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Keep the public instance API compatible with existing consumers.")]
    public bool IsWriteTool(string toolName) => WriteTools.Contains(toolName);

    /// <summary>
    /// Returns tool definitions for the current operation.
    /// </summary>
    public static List<object> GetToolDefinitions() =>
    [
        MakeTool("list_routes", "List all YARP routes with RouteId, cluster, match path, and enabled status."),
        MakeTool("list_clusters", "List all YARP clusters with ClusterId, destinations, and load balancing policy."),
        MakeTool("get_cluster_health", "Get health status of all destinations across all clusters."),
        MakeTool("get_traffic_stats", "Get traffic statistics for a recent time window.", [
            ("minutes", "integer", "Time window in minutes (default: 60)")
        ]),
        MakeTool("list_plugins", "List all installed plugins with name, enabled status, and category."),
        MakeTool("get_config_history", "Get recent configuration change history.", [
            ("count", "integer", "Number of recent changes (default: 10)")
        ]),
        MakeTool("toggle_route", "Enable or disable a YARP route.", [
            ("routeId", "string", "RouteId to toggle", true),
            ("enabled", "boolean", "true=enable, false=disable", true)
        ]),
        MakeTool("create_route", "Create a new YARP route. If the cluster does not exist it will be created.", [
            ("routeId", "string", "Unique route ID", true),
            ("path", "string", "ASP.NET route template e.g. /api/users/{**remainder}", true),
            ("clusterId", "string", "Target cluster ID", true),
            ("destination", "string", "Destination address e.g. http://localhost:5000", false)
        ]),
        MakeTool("delete_route", "Delete a YARP route.", [
            ("routeId", "string", "RouteId to delete", true)
        ]),
        MakeTool("delete_cluster", "Delete a YARP cluster. Fails if routes reference it.", [
            ("clusterId", "string", "ClusterId to delete", true)
        ]),
    ];

    /// <summary>
    /// Handles make tool.
    /// </summary>
    /// <param name="name">The name used for AI function.</param>
    /// <param name="desc">The desc used for AI function.</param>
    /// <param name="props">The optional props for this operation.</param>
    private static object MakeTool(string name, string desc, List<(string, string, string)>? props = null)
    {
        var required = props?.Where(p => p.Item1.Length > 0).Select(p => p.Item1).ToArray() ?? [];
        var properties = new Dictionary<string, object>();
        if (props != null)
        {
            foreach (var (pname, ptype, pdesc) in props)
            {
                properties[pname] = new { type = ptype, description = pdesc };
            }
        }
        return new
        {
            type = "function",
            function = new
            {
                name,
                description = desc,
                parameters = new { type = "object", properties, required }
            }
        };
    }

    // Overload with required flag
    /// <summary>
    /// Handles make tool.
    /// </summary>
    /// <param name="name">The name used for AI function.</param>
    /// <param name="desc">The desc used for AI function.</param>
    /// <param name="props">The props used for AI function.</param>
    private static object MakeTool(string name, string desc, List<(string Name, string Type, string Desc, bool Required)> props)
    {
        var required = props.Where(p => p.Required).Select(p => p.Name).ToArray();
        var properties = new Dictionary<string, object>();

        foreach (var p in props)
        {
            properties[p.Name] = new { type = p.Type, description = p.Desc };
        }

        return new
        {
            type = "function",
            function = new { name, description = desc, parameters = new { type = "object", properties, required } }
        };
    }

    /// <summary>
    /// Execute a read tool and return the result as a JSON string.
    /// </summary>
    /// <param name="toolName">The tool name used for AI function.</param>
    /// <param name="arguments">The arguments used for AI function.</param>
    public async Task<string> ExecuteReadToolAsync(string toolName, JsonElement? arguments)
    {
        if (!await AllowToolAsync(DashboardPermission.Read, toolName))
        {
            return "{\"code\":403,\"error\":\"Operation permission denied.\"}";
        }

        try
        {
            return toolName switch
            {
                "list_routes" => await GetConfigSectionAsync("Routes"),
                "list_clusters" => await GetConfigSectionAsync("Clusters"),
                "get_cluster_health" => await GetConfigSectionAsync("Clusters"),
                "get_traffic_stats" => await GetTrafficStatsAsync(),
                "list_plugins" => await GetPluginsAsync(),
                "get_config_history" => await GetConfigSectionAsync("Routes"),
                _ => "{\"error\":\"Unknown read tool: " + toolName + "\"}"
            };
        }
        catch (Exception ex)
        {
            return "{\"error\":\"" + ex.Message.Replace("\"", "\\\"") + "\"}";
        }
    }

    /// <summary>
    /// Execute a write tool after user confirmation and return the result as a JSON string.
    /// </summary>
    /// <param name="toolName">The tool name used for AI function.</param>
    /// <param name="arguments">The arguments used for AI function.</param>
    public async Task<string> ExecuteWriteToolAsync(string toolName, JsonElement? arguments)
    {
        var permission = toolName == "toggle_plugin" ? DashboardPermission.PluginManagement : DashboardPermission.ConfigurationWrite;
        if (!await AllowToolAsync(permission, toolName))
        {
            return "{\"code\":403,\"error\":\"Operation permission denied.\"}";
        }

        try
        {
            var dynamicConfig = _services.GetRequiredService<IDynamicYarpConfigService>();
            return toolName switch
            {
                "toggle_route" => await ToggleRouteAsync(dynamicConfig, arguments),
                "create_route" => await CreateRouteAsync(dynamicConfig, arguments),
                "delete_route" => await DeleteRouteAsync(dynamicConfig, arguments),
                "delete_cluster" => await DeleteClusterAsync(dynamicConfig, arguments),
                _ => "{\"error\":\"Unknown write tool: " + toolName + "\"}"
            };
        }
        catch (Exception ex)
        {
            return "{\"error\":\"" + ex.Message.Replace("\"", "\\\"") + "\"}";
        }
    }

    /// <summary>
    /// Checks the conditions for allow tool.
    /// </summary>
    /// <param name="permission">The permission used for AI function.</param>
    /// <param name="toolName">The tool name used for AI function.</param>
    private async ValueTask<bool> AllowToolAsync(DashboardPermission permission, string toolName)
    {
        var context = _services.GetService<IHttpContextAccessor>()?.HttpContext;
        // Direct in-process callers are trusted. Network callers retain their request context.
        if (context is null)
        {
            return true;
        }

        return await _services.GetRequiredService<IDashboardAuthorizationService>().IsAuthorizedAsync(context)
               && await _services.GetRequiredService<IDashboardPermissionService>().IsAllowedAsync(context, permission,
                   "Tool." + toolName, context.RequestAborted);
    }

    /// <summary>
    /// Changes whether route is enabled.
    /// </summary>
    /// <param name="cfg">The cfg used for AI function.</param>
    /// <param name="args">The args used for AI function.</param>
    private static async Task<string> ToggleRouteAsync(IDynamicYarpConfigService cfg, JsonElement? args)
    {
        var routeId = GetArg(args, "routeId");
        var enabled = GetBoolArg(args, "enabled");
        if (string.IsNullOrEmpty(routeId))
        {
            return "{\"error\":\"routeId is required\"}";
        }

        var result = await cfg.TrySetRouteEnabled(routeId, enabled, "ai-assistant");
        return JsonSerializer.Serialize(new { routeId, enabled, success = result.Success, message = result.Message });
    }

    /// <summary>
    /// Creates route from the supplied inputs.
    /// </summary>
    /// <param name="cfg">The cfg used for AI function.</param>
    /// <param name="args">The args used for AI function.</param>
    private static async Task<string> CreateRouteAsync(IDynamicYarpConfigService cfg, JsonElement? args)
    {
        var routeId = GetArg(args, "routeId");
        var path = GetArg(args, "path");
        var clusterId = GetArg(args, "clusterId");
        var destination = GetArg(args, "destination");
        if (string.IsNullOrEmpty(routeId) || string.IsNullOrEmpty(path))
        {
            return "{\"error\":\"routeId and path are required\"}";
        }

        // Ensure the target cluster exists before creating the route.
        if (string.IsNullOrEmpty(destination))
        {
            var existingCluster = cfg.GetCluster(clusterId ?? "");
            if (existingCluster == null)
            {
                return "{\"error\":\"cluster '" + clusterId + "' does not exist. Provide a 'destination' to create it.\"}";
            }
        }
        else
        {
            var existing = cfg.GetCluster(clusterId ?? "");
            if (existing == null)
            {
                var addCluster = await cfg.TryAddCluster(clusterId ?? routeId, new Dictionary<string, string> { ["d1"] = destination },
                    loadBalancingPolicy: null, healthCheck: null, source: "ai-assistant", createdBy: "ai-assistant");
                if (!addCluster.Success)
                {
                    return "{\"error\":\"Failed to create cluster: " + addCluster.Message + "\"}";
                }
            }
        }

        var request = new RegisterRouteRequest
        {
            RouteName = routeId,
            ClusterName = clusterId ?? "",
            MatchPath = path,
            DestinationAddress = destination ?? ""
        };
        var result = await cfg.TryAddRoute(request, "ai-assistant", "ai-assistant");
        return JsonSerializer.Serialize(new { routeId, path, clusterId, success = result.Success, message = result.Message });
    }

    /// <summary>
    /// Removes route from the current data.
    /// </summary>
    /// <param name="cfg">The cfg used for AI function.</param>
    /// <param name="args">The args used for AI function.</param>
    private static async Task<string> DeleteRouteAsync(IDynamicYarpConfigService cfg, JsonElement? args)
    {
        var routeId = GetArg(args, "routeId");
        if (string.IsNullOrEmpty(routeId))
        {
            return "{\"error\":\"routeId is required\"}";
        }

        var result = await cfg.TryRemoveRoute(routeId);
        return JsonSerializer.Serialize(new { routeId, success = result.Success, message = result.Message });
    }

    /// <summary>
    /// Removes cluster from the current data.
    /// </summary>
    /// <param name="cfg">The cfg used for AI function.</param>
    /// <param name="args">The args used for AI function.</param>
    private static async Task<string> DeleteClusterAsync(IDynamicYarpConfigService cfg, JsonElement? args)
    {
        var clusterId = GetArg(args, "clusterId");
        if (string.IsNullOrEmpty(clusterId))
        {
            return "{\"error\":\"clusterId is required\"}";
        }

        var result = await cfg.TryRemoveCluster(clusterId);
        return JsonSerializer.Serialize(new { clusterId, success = result.Success, message = result.Message });
    }

    /// <summary>
    /// Returns arg for the current operation.
    /// </summary>
    /// <param name="args">The args used for AI function.</param>
    /// <param name="name">The name used for AI function.</param>
    private static string? GetArg(JsonElement? args, string name)
    {
        if (args == null || args.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (args.Value.TryGetProperty(name, out var el))
        {
            return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
        }

        return null;
    }

    /// <summary>
    /// Returns bool arg for the current operation.
    /// </summary>
    /// <param name="args">The args used for AI function.</param>
    /// <param name="name">The name used for AI function.</param>
    private static bool GetBoolArg(JsonElement? args, string name)
    {
        if (args == null || args.Value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (args.Value.TryGetProperty(name, out var el))
        {
            if (el.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (el.ValueKind == JsonValueKind.False)
            {
                return false;
            }

            return string.Equals(el.GetString(), "true", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// Returns config section for the current operation.
    /// </summary>
    /// <param name="section">The section used for AI function.</param>
    private async Task<string> GetConfigSectionAsync(string section)
    {
        var configService = _services.GetRequiredService<ConfigPersistenceService>();
        var config = await configService.ExportFullConfigAsync();
        var json = JsonSerializer.Serialize(config);
        var node = JsonNode.Parse(json);
        var result = node?["ReverseProxy"]?[section];
        return result?.ToJsonString(new JsonSerializerOptions { WriteIndented = true })
               ?? "{\"error\":\"No " + section + " found\"}";
    }

    /// <summary>
    /// Returns traffic stats for the current operation.
    /// </summary>
    private async Task<string> GetTrafficStatsAsync()
    {
        var configService = _services.GetRequiredService<ConfigPersistenceService>();
        var config = await configService.ExportFullConfigAsync();
        var json = JsonSerializer.Serialize(config);
        var node = JsonNode.Parse(json);
        var routeCount = node?["ReverseProxy"]?["Routes"]?.AsObject().Count ?? 0;
        var clusterCount = node?["ReverseProxy"]?["Clusters"]?.AsObject().Count ?? 0;
        return JsonSerializer.Serialize(new
        {
            routes = routeCount,
            clusters = clusterCount,
            note = "Detailed traffic stats require the TrafficMetrics plugin."
        });
    }

    /// <summary>
    /// Returns plugins for the current operation.
    /// </summary>
    private Task<string> GetPluginsAsync()
    {
        var manager = _services.GetRequiredService<IGatewayPluginManager>();
        return Task.FromResult(JsonSerializer.Serialize(manager.GetAllManifests()));
    }

    /// <summary>
    /// Build the system prompt with current gateway context.
    /// </summary>
    public async Task<string> BuildSystemPromptAsync()
    {
        var configService = _services.GetRequiredService<ConfigPersistenceService>();
        var config = await configService.ExportFullConfigAsync();
        var json = JsonSerializer.Serialize(config);
        var node = JsonNode.Parse(json);
        var routes = node?["ReverseProxy"]?["Routes"]?.AsObject();
        var clusters = node?["ReverseProxy"]?["Clusters"]?.AsObject();

        var routeList = routes?.Select(kvp => $"{kvp.Key} (path: {kvp.Value?["Match"]?["Path"]}, cluster: {kvp.Value?["ClusterId"]})").ToList() ?? [];
        var clusterList = clusters?.Select(kvp =>
        {
            var dests = kvp.Value?["Destinations"]?.AsObject();
            return $"{kvp.Key} ({dests?.Count ?? 0} destinations)";
        }).ToList() ?? [];

        var sb = new StringBuilder();
        sb.AppendLine("You are an AI assistant for the Wafish gateway dashboard.");
        sb.AppendLine("You help users manage routes, clusters, plugins, and monitor gateway health.");
        sb.AppendLine("Read tools (list_*, get_*) execute automatically. Write tools (toggle_*, create_*, delete_*) are executed only after the user confirms a popup dialog, so call them directly whenever the user requests a change.");
        sb.AppendLine("Do NOT ask the user to type a confirmation message - the frontend will show confirm/cancel buttons automatically.");
        sb.AppendLine("Respond in the same language as the user's message.");
        sb.AppendLine();
        sb.AppendLine("Current gateway context:");
        sb.AppendLine($"- Routes ({routeList.Count}): {string.Join(", ", routeList.Take(20))}");
        sb.AppendLine($"- Clusters ({clusterList.Count}): {string.Join(", ", clusterList.Take(20))}");
        sb.AppendLine();
        sb.AppendLine("When asked about routes, clusters, or health, use the appropriate tools.");
        sb.AppendLine("When the user requests a change (enable/disable/create/delete route or cluster), call the corresponding write tool immediately.");

        return sb.ToString();
    }
}

namespace Wafish.Plugins;

/// <summary>
/// Lists the supported values for plugin resource health status.
/// </summary>
public enum PluginResourceHealthStatus
{
    Stopped,
    Starting,
    Healthy,
    Degraded,
    Faulted,
    Stopping
}

/// <summary>
/// Captures a plugin resource's lifecycle state and measured usage.
/// </summary>
/// <param name="ResourceId">The identifier of the resource within its plugin.</param>
/// <param name="ResourceType">The category of resource, such as a connection or worker.</param>
/// <param name="Running">Whether the resource is running.</param>
/// <param name="Health">The observed health of the resource.</param>
/// <param name="StartedAt">The last recorded startup time.</param>
/// <param name="StoppedAt">The last recorded shutdown time.</param>
/// <param name="Message">The diagnostic message that explains the resource state, if available.</param>
/// <param name="Statistics">The measurements reported by the resource, keyed by statistic name.</param>
public sealed record PluginRuntimeResourceSnapshot(
    string ResourceId,
    string ResourceType,
    bool Running,
    PluginResourceHealthStatus Health,
    DateTimeOffset? StartedAt,
    DateTimeOffset? StoppedAt,
    string? Message,
    IReadOnlyDictionary<string, long> Statistics)
{
    /// <summary>
    /// Known units and lifetimes. Undescribed extension values remain available in Statistics.
    /// </summary>
    public IReadOnlyDictionary<string, PluginStatisticDescriptor> Descriptors { get; init; } = PluginStatisticDescriptors.Describe(Statistics);
}

/// <summary>
/// Controllable runtime resource owned by one plugin. Registration in DI does not start the resource.
/// </summary>
public interface IPluginRuntimeResource
{
    string PluginId { get; }
    string ResourceId { get; }
    string ResourceType { get; }
    /// <summary>
    /// Start once. Repeated starts while running are no-ops. Caller cancellation must propagate.
    /// </summary>
    /// <remarks>A failed or cancelled partial start retains cleanup ownership until StopResourceAsync completes.</remarks>
    /// <param name="cancellationToken">A token that cancels the startup.</param>
    ValueTask StartResourceAsync(CancellationToken cancellationToken);
    /// <summary>
    /// Join owned work and release handles. Repeated stops after completion are no-ops.
    /// </summary>
    /// <remarks>Stop must also handle partial startup. Cancellation may interrupt waiting; callers retain ownership and retry cleanup.</remarks>
    /// <param name="cancellationToken">A token that cancels the shutdown.</param>
    ValueTask StopResourceAsync(CancellationToken cancellationToken);
    /// <summary>
    /// Read lifecycle state without starting work. Report faults without exposing credentials.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the health check.</param>
    ValueTask<PluginRuntimeResourceSnapshot> CheckHealthAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Aggregated resource usage for a single plugin.
/// </summary>
/// <param name="PluginId">The unique ID of the gateway plugin.</param>
/// <param name="DisplayName">The plugin name shown to operators.</param>
/// <param name="Enabled">Whether the plugin is enabled.</param>
/// <param name="IsBuiltIn">Whether the plugin ships with the gateway.</param>
/// <param name="MemoryBytes">The memory usage attributed to the plugin in bytes.</param>
/// <param name="RequestCount">The number of requests recorded for this plugin.</param>
/// <param name="ErrorCount">The number of failed requests recorded for this plugin.</param>
/// <param name="AverageLatencyMs">The average request latency in milliseconds.</param>
/// <param name="ActiveResources">The number of this plugin’s resources currently running.</param>
/// <param name="TotalResources">The number of resources owned by this plugin.</param>
/// <param name="OverallHealth">The combined health of the plugin’s resources.</param>
/// <param name="Uptime">The time the plugin has been running.</param>
/// <param name="LastUpdated">The time these measurements were collected.</param>
/// <param name="CustomStatistics">Plugin-specific measurements keyed by name.</param>
public sealed record PluginResourceUsage(
    string PluginId,
    string DisplayName,
    bool Enabled,
    bool IsBuiltIn,
    long MemoryBytes,
    long RequestCount,
    long ErrorCount,
    double AverageLatencyMs,
    int ActiveResources,
    int TotalResources,
    PluginResourceHealthStatus OverallHealth,
    TimeSpan Uptime,
    DateTimeOffset LastUpdated,
    IReadOnlyDictionary<string, long> CustomStatistics)
{
    public IReadOnlyDictionary<string, PluginStatisticDescriptor> Descriptors { get; init; } = PluginStatisticDescriptors.Describe(CustomStatistics);
}

/// <summary>
/// Monitors and aggregates per-plugin resource usage statistics.
/// </summary>
public interface IPluginResourceMonitor
{
    /// <summary>
    /// Get current resource usage for all plugins.
    /// </summary>
    IReadOnlyList<PluginResourceUsage> GetAllUsage();

    /// <summary>
    /// Get resource usage for a specific plugin.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    PluginResourceUsage? GetUsage(string pluginId);

    /// <summary>
    /// Record a request processed by a plugin.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="elapsedMs">The time spent processing the request in milliseconds.</param>
    /// <param name="succeeded">Whether request processing succeeded.</param>
    void RecordRequest(string pluginId, long elapsedMs, bool succeeded);

    /// <summary>
    /// Get aggregated totals across all plugins.
    /// </summary>
    PluginResourceUsageTotals GetTotals();
}

/// <summary>
/// Aggregated totals across all plugins.
/// </summary>
/// <param name="TotalPlugins">The number of plugins known to the monitor.</param>
/// <param name="EnabledPlugins">The number of enabled plugins.</param>
/// <param name="TotalMemoryBytes">The total memory attributed to plugins in bytes.</param>
/// <param name="TotalRequestCount">The number of requests recorded across plugins.</param>
/// <param name="TotalErrorCount">The number of failed requests recorded across plugins.</param>
/// <param name="OverallAverageLatencyMs">The aggregate request latency in milliseconds.</param>
/// <param name="TotalActiveResources">The number of running resources across plugins.</param>
public sealed record PluginResourceUsageTotals(
    int TotalPlugins,
    int EnabledPlugins,
    long TotalMemoryBytes,
    long TotalRequestCount,
    long TotalErrorCount,
    double OverallAverageLatencyMs,
    int TotalActiveResources);


/// <summary>
/// Defines how the host starts, stops, and checks resources owned by plugins.
/// </summary>
public interface IPluginResourceLifecycleCoordinator
{
    /// <summary>
    /// Reconciles the active plugin resource lifecycle coordinator with its source state.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task ReconcileAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns runtime resources for the current operation.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    IReadOnlyList<PluginRuntimeResourceSnapshot> GetRuntimeResources(string pluginId);
}

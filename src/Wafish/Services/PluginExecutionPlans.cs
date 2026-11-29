using System.Collections.Immutable;
using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Stable ordering stages used while compiling and executing gateway plugins.
/// </summary>
public enum PluginExecutionStage
{
    NativeConfiguration = 0,
    PrincipalTransformation = 50,
    PreProxy = 100,
    RateLimit = 200,
    Redirect = 250,
    CacheLookup = 300,
    Retry = 400,
    DestinationSelection = 500,
    Forward = 600,
    PostProxy = 700,
    Telemetry = 800
}

/// <summary>
/// Immutable result produced by a route plugin compiler.
/// </summary>
/// <param name="Binding">The plugin configuration and target resolved for the snapshot.</param>
/// <param name="Stage">The stage included in this compiled route.</param>
/// <param name="RuntimeConfig">The runtime config included in this compiled route.</param>
/// <param name="Route">The YARP route configuration used for this operation.</param>
public sealed record CompiledRoutePlugin(
    PluginBindingSnapshot Binding,
    PluginExecutionStage Stage,
    object RuntimeConfig,
    RouteConfig Route)
{
    /// <summary>
    /// Returns runtime config for the current operation.
    /// </summary>
    public T GetRuntimeConfig<T>() where T : class =>
        RuntimeConfig as T ?? throw new InvalidOperationException(
            $"Plugin '{Binding.PluginId}' runtime config is not {typeof(T).FullName}.");
}

/// <summary>
/// Immutable result produced by a cluster plugin compiler.
/// </summary>
/// <param name="Binding">The plugin configuration and target resolved for the snapshot.</param>
/// <param name="Stage">The stage included in this compiled cluster.</param>
/// <param name="RuntimeConfig">The runtime config included in this compiled cluster.</param>
/// <param name="Cluster">The YARP cluster configuration used for this operation.</param>
public sealed record CompiledClusterPlugin(
    PluginBindingSnapshot Binding,
    PluginExecutionStage Stage,
    object RuntimeConfig,
    ClusterConfig Cluster)
{
    /// <summary>
    /// Returns runtime config for the current operation.
    /// </summary>
    public T GetRuntimeConfig<T>() where T : class =>
        RuntimeConfig as T ?? throw new InvalidOperationException(
            $"Plugin '{Binding.PluginId}' runtime config is not {typeof(T).FullName}.");
}

/// <summary>
/// Compiles route binding JSON once, during snapshot publication.
/// </summary>
public interface IRoutePluginCompiler
{
    /// <summary>
    /// Controls compiler pipeline order when multiple compilers handle the same binding.
    /// </summary>
    int Order => 0;

    /// <summary>
    /// Checks whether the plugin ID belongs to the route plugin compiler.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    bool CanCompile(string pluginId);

    /// <summary>
    /// Validates the supplied configuration and builds the route plugin execution data.
    /// </summary>
    /// <param name="binding">The plugin configuration and target resolved for the snapshot.</param>
    /// <param name="route">The YARP route configuration used for this operation.</param>
    CompiledRoutePlugin Compile(PluginBindingSnapshot binding, RouteConfig route);
}

/// <summary>
/// Compiles cluster binding JSON once, during snapshot publication.
/// </summary>
public interface IClusterPluginCompiler
{
    /// <summary>
    /// Controls compiler pipeline order when multiple compilers handle the same binding.
    /// </summary>
    int Order => 0;

    /// <summary>
    /// Checks whether the plugin ID belongs to the cluster plugin compiler.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    bool CanCompile(string pluginId);

    /// <summary>
    /// Validates the supplied configuration and builds the cluster plugin execution data.
    /// </summary>
    /// <param name="binding">The plugin configuration and target resolved for the snapshot.</param>
    /// <param name="cluster">The YARP cluster configuration used for this operation.</param>
    CompiledClusterPlugin Compile(PluginBindingSnapshot binding, ClusterConfig cluster);
}

/// <summary>
/// Immutable, deterministically ordered execution plan for one route.
/// </summary>
/// <param name="RouteId">The configured ID of the gateway route.</param>
/// <param name="Plugins">The plugins included in this route execution plan.</param>
public sealed record RouteExecutionPlan(
    string RouteId,
    ImmutableArray<CompiledRoutePlugin> Plugins)
{
    /// <summary>
    /// Creates an execution plan for a route with no compiled plugin policies.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    public static RouteExecutionPlan Empty(string routeId) => new(routeId, []);

    /// <summary>
    /// Returns the compiled plugins that run during the selected pipeline stage.
    /// </summary>
    /// <param name="stage">The pipeline stage to select.</param>
    public IEnumerable<CompiledRoutePlugin> ForStage(PluginExecutionStage stage) =>
        Plugins.Where(x => x.Stage == stage);

    /// <summary>
    /// Finds a compiled route policy by its plugin ID.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="plugin">Receives the plugin when the operation succeeds.</param>
    public bool TryGet(string pluginId, out CompiledRoutePlugin? plugin)
    {
        plugin = Plugins.FirstOrDefault(x => string.Equals(x.Binding.PluginId, pluginId, StringComparison.Ordinal));
        return plugin is not null;
    }
}

/// <summary>
/// Immutable, deterministically ordered execution plan for one cluster.
/// </summary>
/// <param name="ClusterId">The configured ID of the destination cluster.</param>
/// <param name="Plugins">The plugins included in this cluster execution plan.</param>
public sealed record ClusterExecutionPlan(
    string ClusterId,
    ImmutableArray<CompiledClusterPlugin> Plugins)
{
    /// <summary>
    /// Creates an execution plan for a cluster with no compiled plugin policies.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    public static ClusterExecutionPlan Empty(string clusterId) => new(clusterId, []);

    /// <summary>
    /// Returns the compiled plugins that run during the selected pipeline stage.
    /// </summary>
    /// <param name="stage">The pipeline stage to select.</param>
    public IEnumerable<CompiledClusterPlugin> ForStage(PluginExecutionStage stage) =>
        Plugins.Where(x => x.Stage == stage);

    /// <summary>
    /// Finds a compiled cluster policy by its plugin ID.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="plugin">Receives the plugin when the operation succeeds.</param>
    public bool TryGet(string pluginId, out CompiledClusterPlugin? plugin)
    {
        plugin = Plugins.FirstOrDefault(x => string.Equals(x.Binding.PluginId, pluginId, StringComparison.Ordinal));
        return plugin is not null;
    }
}

/// <summary>
/// Orders a route or cluster plan so its plugins execute in the required sequence.
/// </summary>
internal static class PluginExecutionPlanOrdering
{
    /// <summary>
    /// Sorts compiled policies into their request execution order.
    /// </summary>
    /// <param name="plugins">The plugins used for plugin execution plan ordering.</param>
    public static ImmutableArray<CompiledRoutePlugin> Order(IEnumerable<CompiledRoutePlugin> plugins) =>
        plugins.OrderBy(x => x.Stage)
            .ThenBy(x => x.Binding.Order)
            .ThenBy(x => x.Binding.PluginId, StringComparer.Ordinal)
            .ThenBy(x => x.Binding.BindingId, StringComparer.Ordinal)
            .ToImmutableArray();

    /// <summary>
    /// Sorts compiled policies into their request execution order.
    /// </summary>
    /// <param name="plugins">The plugins used for plugin execution plan ordering.</param>
    public static ImmutableArray<CompiledClusterPlugin> Order(IEnumerable<CompiledClusterPlugin> plugins) =>
        plugins.OrderBy(x => x.Stage)
            .ThenBy(x => x.Binding.Order)
            .ThenBy(x => x.Binding.PluginId, StringComparer.Ordinal)
            .ThenBy(x => x.Binding.BindingId, StringComparer.Ordinal)
            .ToImmutableArray();
}

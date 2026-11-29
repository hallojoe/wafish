using System.Collections.Immutable;
using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Immutable, fully compiled gateway configuration ready for atomic publication.
/// </summary>
/// <param name="Version">The revision to read, validate, or assign.</param>
/// <param name="CreatedAt">The created at included in this gateway snapshot.</param>
/// <param name="Routes">The routes included in this gateway snapshot.</param>
/// <param name="Clusters">The clusters included in this gateway snapshot.</param>
/// <param name="RoutePlugins">The route plugins included in this gateway snapshot.</param>
/// <param name="ClusterPlugins">The cluster plugins included in this gateway snapshot.</param>
/// <param name="RouteExecutionPlans">The route execution plans included in this gateway snapshot.</param>
/// <param name="ClusterExecutionPlans">The cluster execution plans included in this gateway snapshot.</param>
public sealed record GatewaySnapshot(
    long Version,
    DateTimeOffset CreatedAt,
    ImmutableArray<RouteConfig> Routes,
    ImmutableArray<ClusterConfig> Clusters,
    ImmutableDictionary<string, ImmutableArray<PluginBindingSnapshot>> RoutePlugins,
    ImmutableDictionary<string, ImmutableArray<PluginBindingSnapshot>> ClusterPlugins,
    ImmutableDictionary<string, RouteExecutionPlan> RouteExecutionPlans,
    ImmutableDictionary<string, ClusterExecutionPlan> ClusterExecutionPlans)
{
    /// <summary>
    /// Stable route identities indexed by the current route name.
    /// </summary>
    public ImmutableDictionary<string, string> RouteUidsById { get; init; } = ImmutableDictionary<string, string>.Empty;

    public static GatewaySnapshot Empty { get; } = new(
        0, DateTimeOffset.UnixEpoch, [], [],
        ImmutableDictionary<string, ImmutableArray<PluginBindingSnapshot>>.Empty,
        ImmutableDictionary<string, ImmutableArray<PluginBindingSnapshot>>.Empty,
        ImmutableDictionary<string, RouteExecutionPlan>.Empty,
        ImmutableDictionary<string, ClusterExecutionPlan>.Empty);

    /// <summary>
    /// Attempts to get route execution plan and reports whether it succeeds.
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="plan">Receives the plan when the operation succeeds.</param>
    public bool TryGetRouteExecutionPlan(string routeId, out RouteExecutionPlan? plan) =>
        RouteExecutionPlans.TryGetValue(routeId, out plan);

    /// <summary>
    /// Attempts to get cluster execution plan and reports whether it succeeds.
    /// </summary>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="plan">Receives the plan when the operation succeeds.</param>
    public bool TryGetClusterExecutionPlan(string clusterId, out ClusterExecutionPlan? plan) =>
        ClusterExecutionPlans.TryGetValue(clusterId, out plan);
}

/// <summary>
/// Immutable plugin configuration captured in a gateway snapshot.
/// </summary>
/// <param name="BindingId">The ID of the plugin binding to look up or change.</param>
/// <param name="PluginId">The unique ID of the gateway plugin.</param>
/// <param name="Scope">The scope included in this plugin binding snapshot.</param>
/// <param name="ScopeId">The scope ID included in this plugin binding snapshot.</param>
/// <param name="ConfigJson">The config JSON included in this plugin binding snapshot.</param>
/// <param name="SchemaVersion">The schema version included in this plugin binding snapshot.</param>
/// <param name="ConfigVersion">The config version included in this plugin binding snapshot.</param>
/// <param name="Order">The order included in this plugin binding snapshot.</param>
public sealed record PluginBindingSnapshot(
    string BindingId,
    string PluginId,
    PluginBindingScope Scope,
    string ScopeId,
    string ConfigJson,
    int SchemaVersion,
    long ConfigVersion,
    int Order);

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Wafish.Services;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Plugin.Aggregation;

/// <summary>
/// Describes how a child request obtains its query parameters.
/// </summary>
/// <param name="Name">The name included in this aggregate query.</param>
/// <param name="Value">The value included in this aggregate query.</param>
public sealed record AggregateQuery(string Name, string Value);
/// <summary>
/// Describes one route call included in an aggregate request.
/// </summary>
/// <param name="Name">The name included in this aggregate child.</param>
/// <param name="RouteUid">The stable identifier of the route, which persists through renames.</param>
/// <param name="Path">The path included in this aggregate child.</param>
/// <param name="Query">The optional query for this operation.</param>
/// <param name="ForwardHeaders">The optional forward headers for this operation.</param>
public sealed record AggregateChild(string Name, string RouteUid, string Path, AggregateQuery[]? Query = null, string[]? ForwardHeaders = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? DependsOn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AggregateInput[]? Inputs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Optional { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Method { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AggregateBody? Body { get; init; }
}
/// <summary>
/// Configures child calls and the limits for building an aggregate response.
/// </summary>
public sealed class AggregationOptions
{
    public AggregateChild[] Children { get; set; } = [];
    public int MaxChildren { get; set; } = 4;
    public int Parallelism { get; set; } = 4;
    public int TimeoutSeconds { get; set; } = 10;
    public int MaxChildBytes { get; set; } = 1024 * 1024;
    public int MaxCombinedBytes { get; set; } = 4 * 1024 * 1024;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowPartial { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, AggregateSelection>? Composition { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Composer { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowWrites { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Stream { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxRequestBytes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CacheSeconds { get; set; }
}
/// <summary>
/// Holds the validated settings for one child route call.
/// </summary>
/// <param name="Name">The name included in this compiled aggregate child.</param>
/// <param name="RouteUid">The stable identifier of the route, which persists through renames.</param>
/// <param name="Path">The path included in this compiled aggregate child.</param>
/// <param name="Query">The query included in this compiled aggregate child.</param>
/// <param name="ForwardHeaders">The forward headers included in this compiled aggregate child.</param>
public sealed record CompiledAggregateChild(string Name, string RouteUid, string Path, ImmutableArray<AggregateQuery> Query, ImmutableArray<string> ForwardHeaders);
/// <summary>
/// Holds the validated child routes and execution limits for one aggregation policy.
/// </summary>
/// <param name="Children">The children included in this compiled aggregation.</param>
/// <param name="Parallelism">The parallelism included in this compiled aggregation.</param>
/// <param name="TimeoutSeconds">The timeout in seconds.</param>
/// <param name="MaxChildBytes">The max child bytes included in this compiled aggregation.</param>
/// <param name="MaxCombinedBytes">The max combined bytes included in this compiled aggregation.</param>
public sealed record CompiledAggregation(ImmutableArray<CompiledAggregateChild> Children, int Parallelism, int TimeoutSeconds, int MaxChildBytes, int MaxCombinedBytes)
{
    public CompiledAggregateGraph? Graph { get; init; }
}
/// <summary>
/// Validates route aggregation bindings and prepares the child execution plan.
/// </summary>
/// <param name="support">The optional support for this operation.</param>
/// <param name="snapshots">The optional snapshots for this operation.</param>
public sealed partial class AggregationCompiler(RoutePolicyPipelineSupport? support = null, IGatewaySnapshotPublisher? snapshots = null) : IRoutePluginCompiler, IGatewaySnapshotValidator
{
    private readonly IReadOnlySet<string> _composers = new HashSet<string>();

    /// <summary>
    /// Creates an instance of <see cref="AggregationCompiler"/> with the supplied inputs.
    /// </summary>
    /// <param name="support">The support used for aggregation.</param>
    /// <param name="snapshots">The snapshots used for aggregation.</param>
    /// <param name="composers">The composers used for aggregation.</param>
    public AggregationCompiler(RoutePolicyPipelineSupport? support, IGatewaySnapshotPublisher? snapshots, IEnumerable<IAggregateComposer> composers) : this(support, snapshots)
    {
        var names = composers.Select(c => c.Name).ToArray();
        if (names.Any(n => !Name(n)) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
        {
            throw new ArgumentException("Aggregate composer names must be valid and unique.");
        }

        _composers = names.ToHashSet(StringComparer.Ordinal);
    }
    public const string MetadataKey = "wafish:request-aggregation";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    [GeneratedRegex(@"\{(route|query)\.([A-Za-z0-9_-]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();

    /// <summary>
    /// Checks whether the plugin ID belongs to the aggregation compiler.
    /// </summary>
    /// <param name="id">The ID used for aggregation.</param>
    public bool CanCompile(string id) => id.Equals("request-aggregation", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public CompiledRoutePlugin Compile(PluginBindingSnapshot binding, RouteConfig route)
    {
        support?.RequireEnabled();
        if (binding.SchemaVersion is not (1 or 2))
        {
            throw new ArgumentException("Unsupported aggregation schema.");
        }

        if (!string.IsNullOrEmpty(route.ClusterId) || route.Match.Methods is not { Count: 1 })
        {
            throw new ArgumentException("Aggregate routes require one method and no cluster.");
        }

        if (route.OutputCachePolicy != null && !route.OutputCachePolicy.Equals("disable", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Aggregate response caching is unsupported.");
        }

        var compiled = Compile(JsonSerializer.Deserialize<AggregationOptions>(binding.ConfigJson, Json) ?? throw new ArgumentException("Aggregation configuration is required."), binding.SchemaVersion);
        var writes = compiled.Graph?.AllowWrites == true;
        if (writes ? !AggregationGraphCompiler.WriteMethod(route.Match.Methods[0]) : route.Match.Methods[0] != "GET")
        {
            throw new ArgumentException("Write aggregates require POST, PUT, PATCH, or DELETE parents. Read aggregates require GET.");
        }

        if (compiled.Graph?.Composer is { } composer && !_composers.Contains(composer))
        {
            throw new ArgumentException("Unknown aggregate composer.");
        }

        var metadata = new Dictionary<string, string>(route.Metadata ?? new Dictionary<string, string>()) { [MetadataKey] = binding.ConfigJson };
        return new(binding, PluginExecutionStage.PreProxy, compiled, route with { Metadata = metadata });
    }

    /// <summary>
    /// Validates the supplied configuration and builds the aggregation execution data.
    /// </summary>
    /// <param name="options">The options used for aggregation.</param>
    public static CompiledAggregation Compile(AggregationOptions options) => Compile(options, 1);

    /// <summary>
    /// Validates the supplied configuration and builds the aggregation execution data.
    /// </summary>
    /// <param name="options">The options used for aggregation.</param>
    /// <param name="schemaVersion">The schema version used for aggregation.</param>
    public static CompiledAggregation Compile(AggregationOptions options, int schemaVersion)
    {
        if (schemaVersion is not (1 or 2))
        {
            throw new ArgumentException("Unsupported aggregation schema.");
        }

        if (options.MaxChildren is < 1 or > 8 || options.Children is null || options.Children.Length < 1 || options.Children.Length > options.MaxChildren ||
            options.Parallelism is < 1 or > 8 || options.TimeoutSeconds is < 1 or > 60 || options.MaxChildBytes is < 1 or > 4 * 1024 * 1024 || options.MaxCombinedBytes is < 1 or > 16 * 1024 * 1024)
        {
            throw new ArgumentException("Invalid aggregation limits.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var children = ImmutableArray.CreateBuilder<CompiledAggregateChild>();

        foreach (var child in options.Children)
        {
            if (child == null || !Name(child.Name) || !names.Add(child.Name) || string.IsNullOrWhiteSpace(child.RouteUid) || child.RouteUid.Length > 256)
            {
                throw new ArgumentException("Children require unique names and a route UID.");
            }

            var graph = schemaVersion == 2;
            ValidateTemplate(graph ? AggregationGraphCompiler.ValidateTemplate(child.Path, child.Inputs) : child.Path, true);
            if (!graph && (child.Optional || child.DependsOn is { Length: > 0 } || child.Inputs is { Length: > 0 } || child.Method != null || child.Body != null))
            {
                throw new ArgumentException("Dependent and optional children require schema 2.");
            }

            var query = child.Query ?? [];
            var headers = child.ForwardHeaders ?? [];
            if (query.Length > 32 || headers.Length > 32 || query.Any(q => q == null || !Name(q.Name)) || query.Select(q => q.Name).Distinct(StringComparer.Ordinal).Count() != query.Length)
            {
                throw new ArgumentException("Invalid child query mappings.");
            }

            foreach (var q in query)
            {
                ValidateTemplate(graph ? AggregationGraphCompiler.ValidateTemplate(q.Value, child.Inputs) : q.Value, false);
            }

            if (headers.Any(h => !SafeHeader(h)) || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length)
            {
                throw new ArgumentException("Invalid child header allowlist.");
            }

            children.Add(new(child.Name, child.RouteUid, child.Path, query.ToImmutableArray(), headers.ToImmutableArray()));
        }

        if (schemaVersion == 1 && (options.AllowPartial || options.Composition is { Count: > 0 } || options.Composer != null || options.AllowWrites || options.Stream || options.MaxRequestBytes != null || options.CacheSeconds != null))
        {
            throw new ArgumentException("Custom composition and partial responses require schema 2.");
        }

        return new(children.ToImmutable(), options.Parallelism, options.TimeoutSeconds, options.MaxChildBytes, options.MaxCombinedBytes)
        { Graph = schemaVersion == 2 ? AggregationGraphCompiler.Compile(options) : null };
    }

    /// <inheritdoc/>
    public void Validate(GatewaySnapshot snapshot)
    {
        var ids = snapshot.RouteUidsById.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);

        foreach (var plan in snapshot.RouteExecutionPlans.Values)
        {
            var aggregate = plan.Plugins.FirstOrDefault(p => CanCompile(p.Binding.PluginId));
            if (aggregate == null)
            {
                continue;
            }

            if (snapshot.RoutePlugins.GetValueOrDefault(plan.RouteId, []).Any(p => new[] { "redirect", "request-retry", "response-cache", "claims-transform" }.Contains(p.PluginId, StringComparer.OrdinalIgnoreCase)) ||
                plan.Plugins.Any(p => new[] { "redirect", "request-retry", "response-cache", "claims-transform" }.Contains(p.Binding.PluginId, StringComparer.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Aggregate parents cannot use redirects, retries, response caching, or claims transforms.");
            }

            var config = aggregate.GetRuntimeConfig<CompiledAggregation>();

            foreach (var child in config.Children)
            {
                if (!ids.TryGetValue(child.RouteUid, out var target) || target == plan.RouteId || !snapshot.RouteExecutionPlans.TryGetValue(target, out var targetPlan))
                {
                    throw new ArgumentException("An aggregate child route is unavailable or references itself.");
                }

                var route = snapshot.Routes.Single(r => r.RouteId == target);
                var previous = snapshots?.Current;
                if (previous != null && snapshot.RouteUidsById.TryGetValue(plan.RouteId, out var parentUid))
                {
                    var oldParent = previous.RouteUidsById.FirstOrDefault(p => p.Value == parentUid).Key;
                    var oldTarget = previous.RouteUidsById.FirstOrDefault(p => p.Value == child.RouteUid).Key;
                    var oldRoute = previous.Routes.FirstOrDefault(r => r.RouteId == oldTarget);
                    if (oldRoute != null && !oldRoute.Match.Equals(route.Match) && oldParent != null && previous.RouteExecutionPlans.TryGetValue(oldParent, out var oldPlan))
                    {
                        var oldAggregate = oldPlan.Plugins.FirstOrDefault(p => CanCompile(p.Binding.PluginId));
                        var oldConfig = oldAggregate?.GetRuntimeConfig<CompiledAggregation>();
                        var oldChild = oldConfig?.Children.FirstOrDefault(c => c.Name == child.Name && c.RouteUid == child.RouteUid);
                        var oldMethod = oldChild == null ? null : oldConfig!.Graph?.Nodes[oldConfig.Children.IndexOf(oldChild)].Method ?? "GET";
                        var newMethod = config.Graph?.Nodes[config.Children.IndexOf(child)].Method ?? "GET";
                        if (oldChild != null && oldMethod == newMethod && oldChild.Path == child.Path && oldChild.Query.SequenceEqual(child.Query) && oldChild.ForwardHeaders.SequenceEqual(child.ForwardHeaders))
                        {
                            throw new ArgumentException("A referenced route match changed. Update its aggregate child request in the same change set.");
                        }
                    }
                }

                var method = config.Graph?.Nodes[config.Children.IndexOf(child)].Method ?? "GET";
                if (config.Graph?.CacheSeconds != null && (route.OutputCachePolicy != null && !route.OutputCachePolicy.Equals("disable", StringComparison.OrdinalIgnoreCase) ||
                    targetPlan.Plugins.Any(p => p.Binding.PluginId.Equals("response-cache", StringComparison.OrdinalIgnoreCase)) ||
                    snapshot.RoutePlugins.GetValueOrDefault(target, []).Any(p => p.PluginId.Equals("response-cache", StringComparison.OrdinalIgnoreCase))))
                {
                    throw new ArgumentException("Aggregate caching cannot be combined with child response caches.");
                }

                if (method != "GET" && (targetPlan.Plugins.Any(p => p.Binding.PluginId.Equals("request-retry", StringComparison.OrdinalIgnoreCase)) ||
                                        snapshot.RoutePlugins.GetValueOrDefault(target, []).Any(p => p.PluginId.Equals("request-retry", StringComparison.OrdinalIgnoreCase))))
                {
                    throw new ArgumentException("Write aggregate children cannot use request retries.");
                }

                if (string.IsNullOrEmpty(route.ClusterId) || !snapshot.Clusters.Any(c => c.ClusterId == route.ClusterId) ||
                    route.Match.Methods is { Count: > 0 } && !route.Match.Methods.Contains(method, StringComparer.OrdinalIgnoreCase) ||
                    targetPlan.Plugins.Any(p => new[] { "redirect", "request-aggregation" }.Contains(p.Binding.PluginId, StringComparer.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("Aggregate children must be available matching proxy routes without redirects or aggregation.");
                }
            }
        }
    }

    /// <summary>
    /// Resolves aggregation using the available inputs.
    /// </summary>
    /// <param name="config">The config used for aggregation.</param>
    /// <param name="parent">The HTTP context that carries the request and response.</param>
    public static InternalRouteCall[] Resolve(CompiledAggregation config, HttpContext parent) => config.Children.Select(child =>
        new InternalRouteCall(child.RouteUid, Expand(child.Path, parent, true), QueryString.Create(child.Query.Select(q => new KeyValuePair<string, string?>(q.Name, Expand(q.Value, parent, false)))).Value ?? "", child.ForwardHeaders)).ToArray();

    /// <summary>
    /// Handles expand aggregation.
    /// </summary>
    /// <param name="template">The template used for aggregation.</param>
    /// <param name="parent">The HTTP context that carries the request and response.</param>
    /// <param name="path">The path used for aggregation.</param>
    internal static string Expand(string template, HttpContext parent, bool path)
    {
        var result = Tokens().Replace(template, match =>
        {
            string? value;
            if (match.Groups[1].Value == "route")
            {
                value = parent.Request.RouteValues.TryGetValue(match.Groups[2].Value, out var route) ? Convert.ToString(route, System.Globalization.CultureInfo.InvariantCulture) : null;
            }
            else
            {
                var values = parent.Request.Query[match.Groups[2].Value];
                value = values.Count == 1 ? values[0] : null;
            }
            if (string.IsNullOrEmpty(value) || value.Length > 4096 || value.Any(char.IsControl) || path && (value is "." or ".." || value.IndexOfAny(['/', '\\', '%']) >= 0))
            {
                throw new InternalRouteException(400, "invalid_aggregate_input");
            }

            return path ? Uri.EscapeDataString(value) : value;
        });
        if (result.Length > 8192)
        {
            throw new InternalRouteException(400, "aggregate_input_limit");
        }

        return result;
    }

    /// <summary>
    /// Validates template before it is used.
    /// </summary>
    /// <param name="template">The template to check before use.</param>
    /// <param name="path">The path to check before use.</param>
    private static void ValidateTemplate(string template, bool path)
    {
        if (string.IsNullOrEmpty(template) || template.Length > 4096 || template.Any(char.IsControl))
        {
            throw new ArgumentException("Invalid child template.");
        }

        var literal = Tokens().Replace(template, "value");
        if (literal.Contains('{') || literal.Contains('}') || path && (!literal.StartsWith('/') || literal.StartsWith("//") || literal.IndexOfAny(['\\', '?', '#', '%']) >= 0 || literal.Split('/').Any(s => s is "." or "..")))
        {
            throw new ArgumentException("Use local paths and {route.name} or {query.name} placeholders.");
        }
    }

    /// <summary>
    /// Checks the conditions for name aggregation.
    /// </summary>
    /// <param name="name">The name used for aggregation.</param>
    internal static bool Name(string? name) => !string.IsNullOrEmpty(name) && name.Length <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>
    /// Checks the conditions for safe header.
    /// </summary>
    /// <param name="header">The header used for aggregation.</param>
    internal static bool SafeHeader(string? header) => header != null && Name(header) && !header.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) &&
        !new[] { "Host", "Connection", "Content-Length", "Transfer-Encoding", "Forwarded", "Accept-Encoding", "Range", "If-Range", "If-Match", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since", "Upgrade", "TE", "Trailer", "Proxy-Authorization", "Proxy-Authenticate", "Keep-Alive" }.Contains(header, StringComparer.OrdinalIgnoreCase);
}

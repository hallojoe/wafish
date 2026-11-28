using System.Text.Json;
using System.Text.Json.Serialization;
using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Runtime.Management;

/// <summary>Registration marker for a dedicated controller process.</summary>
public sealed class ControllerProcessRole;

public sealed record ManagedConfiguration(int Protocol, int Schema, RouteConfig[] Routes, ClusterConfig[] Clusters, PluginBindingEntity[] Bindings)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? VisitorSites { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Wafish.Plugin.ExternalLogin.VisitorProviderProfiles? VisitorProviders { get; init; }
    public Dictionary<string, string> RouteUids { get; init; } = [];
    public Dictionary<string, string> ClusterUids { get; init; } = [];
}
public sealed record ManagedRevision(string Group, long Revision, ManagedConfiguration Configuration);
public sealed record GatewayReport(int Protocol, long Desired, long Downloaded, long Active, string Outcome, long Observation = 0);
public sealed record GatewayPoll(int Protocol, long Desired, ManagedRevision? Update, long Observation = 0);

/// <summary>Wire bounds and reference-only configuration. Runtime compilation adds plugin and YARP validation.</summary>
public static class ManagedConfigurationRules
{
    public const int MaximumBytes = 1024 * 1024;
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 32 };
    public static bool Id(string value) => value is { Length: > 0 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    public static void Validate(ManagedConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Protocol != 1 || config.Schema != 1 || config.Routes is null || config.Clusters is null || config.Bindings is null ||
            config.Routes.Length > 1000 || config.Clusters.Length > 1000 || config.Bindings.Length > 4000)
            throw new ArgumentException("Unsupported or oversized managed configuration.");
        if (config.VisitorSites is { } sites && (sites.Length > 32 || sites.Distinct().Count() != sites.Length || sites.Any(s => !Wafish.Storage.VisitorIdentityRules.Origin(s))))
            throw new ArgumentException("Invalid managed visitor websites.");
        if (config.VisitorProviders is { } providers)
        {
            Wafish.Plugin.ExternalLogin.VisitorProviderProfileRules.Validate(providers.Draft);
            if (providers.Revision < 1 || providers.Generations is not { Length: >= 1 and <= 8 } || providers.Generations.Any(g => g == null) || !providers.Generations.Any(g => g.Id == providers.DesiredGeneration))
                throw new ArgumentException("Invalid managed providers.");
            foreach (var generation in providers.Generations) Wafish.Plugin.ExternalLogin.VisitorProviderProfileRules.Validate(generation.Sites);
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, Json);
        if (bytes.Length > MaximumBytes) throw new ArgumentException("Managed configuration exceeds one MiB.");
        var routes = config.Routes.Select(r => r.RouteId).ToHashSet(StringComparer.Ordinal);
        var clusters = config.Clusters.Select(c => c.ClusterId).ToHashSet(StringComparer.Ordinal);
        if (routes.Count != config.Routes.Length || clusters.Count != config.Clusters.Length || routes.Any(id => !Id(id)) || clusters.Any(id => !Id(id)) ||
            config.Routes.Any(r => r.ClusterId != null && !clusters.Contains(r.ClusterId)) || config.Bindings.Select(b => b.Id).Distinct().Count() != config.Bindings.Length)
            throw new ArgumentException("Invalid managed route or cluster identities.");
        var routeUids = Uids(config.RouteUids, routes, "route");
        var clusterUids = Uids(config.ClusterUids, clusters, "cluster");
        foreach (var binding in config.Bindings)
        {
            if (!Id(binding.Id) || !Id(binding.PluginId) ||
                binding.RouteUid is { } routeUid && (!routeUids.TryGetValue(routeUid, out var routeId) || routeId != binding.ScopeId) ||
                binding.ClusterUid is { } clusterUid && (!clusterUids.TryGetValue(clusterUid, out var clusterId) || clusterId != binding.ScopeId) ||
                !(binding.Scope == PluginBindingScope.Route ? routes : binding.Scope == PluginBindingScope.Cluster ? clusters : []).Contains(binding.ScopeId))
                throw new ArgumentException("Managed bindings require valid named scopes.");
            using var settings = JsonDocument.Parse(binding.ConfigJson, new JsonDocumentOptions { MaxDepth = 24 });
            ReferencesOnly(settings.RootElement);
        }
        using var document = JsonDocument.Parse(bytes);
        ReferencesOnly(document.RootElement);
    }
    public static Dictionary<string, string> Uids(Dictionary<string, string> configured, IEnumerable<string> names, string kind)
    {
        ArgumentNullException.ThrowIfNull(configured);
        var ids = names.ToHashSet(StringComparer.Ordinal);
        if (configured.Count == 0) return ids.ToDictionary(id => Wafish.Storage.StableUid.FromKey(kind, id), id => id);
        if (configured.Count != ids.Count || configured.Keys.Any(id => id.Length != 32 || !id.All(char.IsAsciiHexDigit)) ||
            !configured.Values.ToHashSet(StringComparer.Ordinal).SetEquals(ids)) throw new ArgumentException("Invalid managed stable identities.");
        return new(configured, StringComparer.Ordinal);
    }
    private static void ReferencesOnly(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
            {
                var name = property.Name.Replace("_", "").Replace("-", "").ToLowerInvariant();
                if (name is "password" or "secret" or "clientsecret" or "apikey" or "connectionstring" or "privatekey" or "signingkey" or "authorization" or "cookie" ||
                    name is "requestheader" or "requestheaderoriginalhost" && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString()?.Equals("Authorization", StringComparison.OrdinalIgnoreCase) == true)
                    throw new ArgumentException("Managed configuration must use gateway secret references.");
                ReferencesOnly(property.Value);
            }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) ReferencesOnly(item);
        else if (value.ValueKind == JsonValueKind.String && Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("Managed addresses cannot contain credentials.");
    }
}

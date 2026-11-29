using System.Collections.Immutable;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wafish.Services;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Plugin.RouteAuthorization;

/// <summary>
/// Describes a claim that the request principal must satisfy to access a route.
/// </summary>
/// <param name="Type">The type included in this claim requirement.</param>
/// <param name="AllowedValues">The allowed values included in this claim requirement.</param>
public sealed record ClaimRequirement(string Type, string[] AllowedValues);
/// <summary>
/// Holds the settings that control route authorization.
/// </summary>
public sealed class RouteAuthorizationOptions
{
    public string[] AllowedScopes { get; set; } = [];
    public ClaimRequirement[] Claims { get; set; } = [];
}
/// <summary>
/// Holds validated claim requirement data for use during request processing.
/// </summary>
/// <param name="Type">The type included in this compiled claim requirement.</param>
/// <param name="AllowedValues">The allowed values included in this compiled claim requirement.</param>
public sealed record CompiledClaimRequirement(string Type, ImmutableHashSet<string> AllowedValues);
/// <summary>
/// Holds validated route authorization data for use during request processing.
/// </summary>
/// <param name="AllowedScopes">The allowed scopes included in this compiled route authorization.</param>
/// <param name="Claims">The claims included in this compiled route authorization.</param>
public sealed record CompiledRouteAuthorization(ImmutableHashSet<string> AllowedScopes, ImmutableArray<CompiledClaimRequirement> Claims)
{
    /// <summary>
    /// Checks the conditions for allows compiled route authorization.
    /// </summary>
    /// <param name="principal">The principal whose identity and claims are used by this operation.</param>
    public bool Allows(ClaimsPrincipal principal)
    {
        var identities = principal.Identities.Where(i => i.IsAuthenticated).ToArray();
        if (identities.Length == 0)
        {
            return false;
        }

        var claims = identities.SelectMany(i => i.Claims).ToArray();
        if (AllowedScopes.Count > 0 && !claims.Where(c => c.Type is "scope" or "scp")
                .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Any(AllowedScopes.Contains))
        {
            return false;
        }

        return Claims.All(requirement => claims.Any(c => c.Type == requirement.Type && requirement.AllowedValues.Contains(c.Value)));
    }
}
/// <summary>
/// Validates route authorization settings and prepares them for runtime use.
/// </summary>
public sealed class RouteAuthorizationCompiler : IRoutePluginCompiler
{
    internal const string MetadataKey = "wafish:route-authorization";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly RoutePolicyPipelineSupport? _support;

    /// <summary>
    /// Creates an instance of <see cref="RouteAuthorizationCompiler"/> with the supplied inputs.
    /// </summary>
    /// <param name="support">The optional support for this operation.</param>
    public RouteAuthorizationCompiler(RoutePolicyPipelineSupport? support = null) => _support = support;

    /// <inheritdoc/>
    public bool CanCompile(string pluginId) => pluginId.Equals("route-authorization", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public CompiledRoutePlugin Compile(PluginBindingSnapshot binding, RouteConfig route)
    {
        _support?.RequireEnabled();
        if (binding.SchemaVersion != 1)
        {
            throw new ArgumentException("Unsupported route authorization schema.");
        }

        if (route.AuthorizationPolicy?.Equals("anonymous", StringComparison.OrdinalIgnoreCase) == true)
        {
            throw new ArgumentException("Route authorization cannot be bound to an anonymous route.");
        }

        var options = JsonSerializer.Deserialize<RouteAuthorizationOptions>(binding.ConfigJson, Json) ?? throw new ArgumentException("Authorization configuration is required.");
        var compiled = Compile(options);
        var metadata = new Dictionary<string, string>(route.Metadata ?? new Dictionary<string, string>()) { [MetadataKey] = binding.ConfigJson };
        return new(binding, PluginExecutionStage.PreProxy, compiled, route with { Metadata = metadata });
    }

    /// <summary>
    /// Validates the supplied configuration and builds the route authorization execution data.
    /// </summary>
    /// <param name="options">The options used for route authorization.</param>
    public static CompiledRouteAuthorization Compile(RouteAuthorizationOptions options)
    {
        if (options.AllowedScopes == null || options.Claims == null || options.AllowedScopes.Length > 32 || options.Claims.Length > 32 || options.AllowedScopes.Length + options.Claims.Length == 0)
        {
            throw new ArgumentException("Specify 1–32 scopes or claim requirements per category.");
        }

        if (options.AllowedScopes.Any(s => !Valid(s, 256) || s.Any(char.IsWhiteSpace)) || options.AllowedScopes.Distinct(StringComparer.Ordinal).Count() != options.AllowedScopes.Length)
        {
            throw new ArgumentException("Invalid or duplicate allowed scopes.");
        }

        var claims = ImmutableArray.CreateBuilder<CompiledClaimRequirement>();
        var types = new HashSet<string>(StringComparer.Ordinal);

        foreach (var requirement in options.Claims)
        {
            if (requirement == null || !Valid(requirement.Type, 256) || !types.Add(requirement.Type) || requirement.AllowedValues is not { Length: >= 1 and <= 32 } ||
                requirement.AllowedValues.Any(v => !Valid(v, 1024)) || requirement.AllowedValues.Distinct(StringComparer.Ordinal).Count() != requirement.AllowedValues.Length)
            {
                throw new ArgumentException("Invalid or duplicate claim requirement.");
            }

            claims.Add(new(requirement.Type, requirement.AllowedValues.ToImmutableHashSet(StringComparer.Ordinal)));
        }

        return new(options.AllowedScopes.ToImmutableHashSet(StringComparer.Ordinal), claims.ToImmutable());
    }

    /// <summary>
    /// Checks the conditions for valid route authorization.
    /// </summary>
    /// <param name="value">The value used for route authorization.</param>
    /// <param name="length">The length used for route authorization.</param>
    private static bool Valid(string value, int length) => !string.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(char.IsControl);
}

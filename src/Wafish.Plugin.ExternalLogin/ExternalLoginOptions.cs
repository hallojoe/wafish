using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Wafish.Plugin.ExternalLogin;

public sealed class ExternalLoginOptions
{
    public string RedisConnectionReference { get; set; } = "";
    public string Namespace { get; set; } = "wafish-visitor";
    /// <summary>Use a namespace hash tag for Redis Cluster. Requires an offline migration from legacy keys.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseRedisCluster { get; set; }
    public string KeyRingPath { get; set; } = "";
    public string? KeyCertificatePath { get; set; }
    public string? KeyCertificatePasswordReference { get; set; }
    public ExternalLoginSite[] Sites { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnableLiveProviders { get; set; }
}

public sealed class ExternalLoginSite
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnableAccountLinking { get; set; }
    public string Id { get; set; } = "";
    public string Origin { get; set; } = "";
    public int IdleMinutes { get; set; } = 30;
    public int AbsoluteMinutes { get; set; } = 480;
    public ExternalLoginProvider[] Providers { get; set; } = [];
    public ExternalLoginApiTarget[] ApiTargets { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VisitorApiTokenOptions? ApiTokens { get; set; }
}

public sealed class ExternalLoginProvider
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; set; }
    /// <summary>Oidc (default) or GitHub. GitHub uses fixed public GitHub endpoints.</summary>
    public string Type { get; set; } = "Oidc";
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string? ClientIdReference { get; set; }
    public string ClientSecretReference { get; set; } = "";
    public string[] Scopes { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnableBackchannelLogout { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnableProviderLogout { get; set; }
}

public sealed class ExternalLoginApiTarget
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public VisitorApiTokenMode TokenMode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ApplicationPolicy { get; set; }
    public string Id { get; set; } = "";
    public string[] Origins { get; set; } = [];
    public string Audience { get; set; } = "";
    public string[] RequiredScopes { get; set; } = [];
}

/// <summary>A private startup copy. Configuration reloads never alter authentication schemes.</summary>
public sealed class ExternalLoginCatalog
{
    private readonly ExternalLoginOptions _options;
    private ExternalLoginCatalog? _active;
    internal Dictionary<string, string> SessionEpochs { get; set; } = [];
    private readonly Dictionary<string, string> _clients = new(StringComparer.Ordinal);
    internal ExternalLoginOptions Options => Volatile.Read(ref _active)?.Options ?? _options;
    private readonly Dictionary<string, string> _stamps;
    internal string Stamp(string site) => Volatile.Read(ref _active)?.Stamp(site) ?? _stamps[site];
    internal string Stamp(string site, string provider)
    {
        if (Volatile.Read(ref _active) is { } active) return active.Stamp(site, provider);
        if (!Options.EnableLiveProviders) return Stamp(site);
        var profile = Site(site); var identity = profile.Providers.Single(p => p.Id == provider);
        var id = _clients.GetValueOrDefault(OidcScheme(site, provider), identity.ClientId);
        return VisitorSessionIdentity.Digest(profile.Id, profile.Origin, provider, identity.Type, identity.Authority, id, string.Join(' ', identity.Scopes), SessionEpochs.GetValueOrDefault(OidcScheme(site, provider), "startup"));
    }
    internal void ResolveClient(string site, string provider, string client) => _clients[OidcScheme(site, provider)] = client;
    internal void Activate(ExternalLoginCatalog catalog) => Volatile.Write(ref _active, catalog);
    internal bool Accepts(string site, string provider, string? stamp)
    {
        if (Volatile.Read(ref _active) is { } active) return active.Accepts(site, provider, stamp);
        var profile = _options.Sites.SingleOrDefault(s => s.Id == site);
        return profile?.Providers.Any(p => p.Id == provider && p.Enabled != false) == true && Stamp(site, provider) == stamp;
    }
    public ExternalLoginCatalog(ExternalLoginOptions options)
    {
        _options = JsonSerializer.Deserialize<ExternalLoginOptions>(JsonSerializer.Serialize(options))!;
        // ConfigurationBinder appends to initialized arrays. Apply defaults only after binding and cloning.
        foreach (var provider in Options.Sites?.Where(s => s != null).SelectMany(s => s.Providers ?? []) ?? [])
            if (provider?.Scopes is { Length: 0 } && provider.Type == "Oidc") provider.Scopes = ["openid", "profile"];
        Validate(Options);
        _stamps = Options.Sites!.ToDictionary(s => s.Id, ProfileStamp, StringComparer.Ordinal);
    }
    internal ExternalLoginSite Site(string id) => Options.Sites.SingleOrDefault(s => s.Id == id)
        ?? throw new ArgumentException("Unknown external login site.");
    internal ExternalLoginSite? ForOrigin(string origin) => Options.Sites.SingleOrDefault(s => s.Origin == origin);
    internal static string ProfileStamp(ExternalLoginSite site)
    {
        if (site.ApiTokens != null)
        {
            site = JsonSerializer.Deserialize<ExternalLoginSite>(JsonSerializer.Serialize(site))!;
            site.ApiTokens = null; // Signing credentials do not change the visitor identity or invalidate cookies.
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(site)));
    }
    internal static string CookieScheme(string site) => "Wafish.Visitor." + site;
    internal static string OidcScheme(string site, string provider) => CookieScheme(site) + "." + provider;
    internal static string Callback(string site, string provider) => $"/_wafish/auth/callback/{site}/{provider}";
    internal static string Backchannel(string site, string provider) => $"/_wafish/auth/backchannel/{site}/{provider}";
    internal static string SignedOut(string site, string provider) => $"/_wafish/auth/signed-out/{site}/{provider}";
    internal static bool Identifier(string value) => value is { Length: > 0 and <= 64 } && Regex.IsMatch(value, "^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant);
    internal static bool HttpsOrigin(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.UserInfo.Length == 0 && value == uri.GetLeftPart(UriPartial.Authority);
    private static void Validate(ExternalLoginOptions options)
    {
        if (!Identifier(options.Namespace) || !Path.IsPathFullyQualified(options.KeyRingPath) || string.IsNullOrWhiteSpace(options.RedisConnectionReference))
            throw new ArgumentException("External login requires a namespace, absolute key directory, and Redis configuration reference.");
        if (options.Sites is not { Length: >= 1 and <= 32 } || options.Sites.Select(s => s.Id).Distinct().Count() != options.Sites.Length ||
            options.Sites.Select(s => s.Origin).Distinct().Count() != options.Sites.Length) throw new ArgumentException("Specify unique external login sites and origins.");
        foreach (var site in options.Sites)
        {
            if (!Identifier(site.Id) || !HttpsOrigin(site.Origin) || site.IdleMinutes is < 1 or > 480 || site.AbsoluteMinutes < site.IdleMinutes || site.AbsoluteMinutes > 1440)
                throw new ArgumentException("Invalid external login site or session lifetime.");
            if (options.Sites.Any(s => s != site && new Uri(s.Origin).Host == new Uri(site.Origin).Host))
                throw new ArgumentException("Site cookie hosts must be unique, including across ports.");
            if (site.Providers == null || site.Providers.Length > 16 || !options.EnableLiveProviders && site.Providers.Length == 0 || site.Providers.Select(p => p.Id).Distinct().Count() != site.Providers.Length)
                throw new ArgumentException("Specify unique login providers.");
            foreach (var provider in site.Providers)
            {
                if (!Identifier(provider.Id) || provider.Type is not ("Oidc" or "GitHub") ||
                    string.IsNullOrWhiteSpace(provider.ClientId) == string.IsNullOrWhiteSpace(provider.ClientIdReference) ||
                    string.IsNullOrWhiteSpace(provider.ClientSecretReference) || provider.DisplayName.Length > 128 ||
                    provider.Scopes is not { Length: <= 32 } || provider.Scopes.Any(s => !Scope(s)))
                    throw new ArgumentException("Invalid login provider settings.");
                if (provider.Type == "Oidc" && (!Uri.TryCreate(provider.Authority, UriKind.Absolute, out var authority) || authority.Scheme != "https" ||
                    authority.UserInfo.Length != 0 || authority.Query.Length != 0 || authority.Fragment.Length != 0 || !provider.Scopes.Contains("openid")))
                    throw new ArgumentException("Invalid OIDC provider settings.");
                if (provider.Type == "GitHub" && (provider.Authority.Length != 0 || provider.Scopes.Length != 0 || provider.EnableBackchannelLogout || provider.EnableProviderLogout))
                    throw new ArgumentException("GitHub login uses fixed endpoints and no additional OAuth scopes.");
            }
            if (site.ApiTargets == null || site.ApiTargets.Length > 32 || site.ApiTargets.Select(t => t.Id).Distinct().Count() != site.ApiTargets.Length)
                throw new ArgumentException("Specify unique API targets.");
            if (site.ApiTokens is { } tokens && (string.IsNullOrWhiteSpace(tokens.SigningKeyReference) || tokens.LifetimeSeconds is < 30 or > 300 ||
                tokens.VerificationKeyReferences is not { Length: <= 7 } || tokens.VerificationKeyReferences.Any(string.IsNullOrWhiteSpace)))
                throw new ArgumentException("Invalid application signing settings.");
            foreach (var target in site.ApiTargets)
                if (!Enum.IsDefined(target.TokenMode) || target.TokenMode == VisitorApiTokenMode.WafishIssued && (site.ApiTokens == null || string.IsNullOrWhiteSpace(target.ApplicationPolicy) || target.ApplicationPolicy.Length > 256) || !Identifier(target.Id) || string.IsNullOrWhiteSpace(target.Audience) || target.Audience.Length > 256 ||
                    target.Origins is not { Length: >= 1 and <= 16 } || target.Origins.Any(o => !HttpsOrigin(o)) ||
                    target.RequiredScopes is not { Length: >= 1 and <= 32 } || target.RequiredScopes.Any(s => !Scope(s)))
                    throw new ArgumentException("Invalid API target settings.");
        }
    }
    internal static bool Scope(string value) => value is { Length: >= 1 and <= 256 } && value.All(c => c is >= '!' and <= '~' && c != '"' && c != '\\');
}

internal static class AuthenticationPropertyLookup
{
    internal static string? GetItem(this IDictionary<string, string?> properties, string key) => properties.TryGetValue(key, out var value) ? value : null;
}

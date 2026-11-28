using System.Text.Json;
namespace Wafish.Plugin.ExternalLogin;

public sealed record VisitorProviderSite(string Id, string Origin, ExternalLoginProvider[] Providers);
public sealed record VisitorProviderGeneration(string Id, DateTimeOffset Created, VisitorProviderSite[] Sites, DateTimeOffset? RetireAfter = null, Dictionary<string, string>? SessionEpochs = null, long Revision = 0);
public sealed record VisitorProviderProfiles(long Revision, string? DesiredGeneration, VisitorProviderSite[] Draft, VisitorProviderGeneration[] Generations)
{
    public static VisitorProviderProfiles Empty { get; } = new(0, null, [], []);
}

public static class VisitorProviderProfileRules
{
    public static readonly TimeSpan CallbackRetention = TimeSpan.FromMinutes(20);
    public static void Validate(VisitorProviderSite[] sites)
    {
        if (sites is not { Length: >= 1 and <= 32 } || sites.Any(s => s == null || s.Providers == null || s.Providers.Any(p => p == null || p.Authority == null || p.DisplayName == null || p.ClientSecretReference == null))) throw new ArgumentException("Provider profiles require fixed website identities.");
        // Reuse registration validation without resolving credentials on the controller.
        _ = new ExternalLoginCatalog(new() { EnableLiveProviders = true, RedisConnectionReference = "validation", KeyRingPath = Path.GetTempPath(),
            Sites = sites.Select(s => new ExternalLoginSite { Id = s.Id, Origin = s.Origin, Providers = s.Providers }).ToArray() });
        if (sites.SelectMany(s => s.Providers).Any(p => p.ClientId?.Length > 256 || p.ClientIdReference?.Length > 256 || p.ClientSecretReference.Length > 256 || p.Authority.Length > 2048))
            throw new ArgumentException("Provider settings exceed their bounds.");
    }
    internal static ExternalLoginOptions Apply(ExternalLoginOptions current, VisitorProviderSite[] sites)
    {
        Validate(sites);
        var copy = JsonSerializer.Deserialize<ExternalLoginOptions>(JsonSerializer.Serialize(current))!;
        if (!copy.EnableLiveProviders || sites.Length != copy.Sites.Length || sites.Any(s => !copy.Sites.Any(c => c.Id == s.Id && c.Origin == s.Origin)))
            throw new ArgumentException("Live providers require explicit opt-in and matching startup websites.");
        foreach (var site in copy.Sites) site.Providers = sites.Single(s => s.Id == site.Id).Providers;
        return copy;
    }
}

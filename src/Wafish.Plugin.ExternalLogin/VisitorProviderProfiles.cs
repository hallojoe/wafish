using System.Text.Json;
namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Groups the identity providers configured for one visitor site and origin.
/// </summary>
/// <param name="Id">The ID included in this visitor provider site.</param>
/// <param name="Origin">The origin included in this visitor provider site.</param>
/// <param name="Providers">The providers included in this visitor provider site.</param>
public sealed record VisitorProviderSite(string Id, string Origin, ExternalLoginProvider[] Providers);
/// <summary>
/// Captures a version of visitor provider settings for activation and retirement.
/// </summary>
/// <param name="Id">The ID included in this visitor provider generation.</param>
/// <param name="Created">The created included in this visitor provider generation.</param>
/// <param name="Sites">The sites included in this visitor provider generation.</param>
/// <param name="RetireAfter">The optional retire after for this operation.</param>
/// <param name="SessionEpochs">The optional session epochs for this operation.</param>
/// <param name="Revision">The revision included in this visitor provider generation.</param>
public sealed record VisitorProviderGeneration(string Id, DateTimeOffset Created, VisitorProviderSite[] Sites, DateTimeOffset? RetireAfter = null, Dictionary<string, string>? SessionEpochs = null, long Revision = 0);
/// <summary>
/// Tracks draft providers and the generations used by the gateway.
/// </summary>
/// <param name="Revision">The revision included in this visitor provider profiles.</param>
/// <param name="DesiredGeneration">The desired generation included in this visitor provider profiles.</param>
/// <param name="Draft">The draft included in this visitor provider profiles.</param>
/// <param name="Generations">The generations included in this visitor provider profiles.</param>
public sealed record VisitorProviderProfiles(long Revision, string? DesiredGeneration, VisitorProviderSite[] Draft, VisitorProviderGeneration[] Generations)
{
    public static VisitorProviderProfiles Empty { get; } = new(0, null, [], []);
}

/// <summary>
/// Checks whether visitor provider profiles can be prepared for activation.
/// </summary>
public static class VisitorProviderProfileRules
{
    public static readonly TimeSpan CallbackRetention = TimeSpan.FromMinutes(20);

    /// <summary>
    /// Checks the supplied sites before it is used by visitor provider profile rules.
    /// </summary>
    /// <param name="sites">The sites to check before use.</param>
    public static void Validate(VisitorProviderSite[] sites)
    {
        if (sites is not { Length: >= 1 and <= 32 } || sites.Any(s => s == null || s.Providers == null || s.Providers.Any(p => p == null || p.Authority == null || p.DisplayName == null || p.ClientSecretReference == null)))
        {
            throw new ArgumentException("Provider profiles require fixed website identities.");
        }

        // Reuse registration validation without resolving credentials on the controller.
        _ = new ExternalLoginCatalog(new()
        {
            EnableLiveProviders = true,
            RedisConnectionReference = "validation",
            KeyRingPath = Path.GetTempPath(),
            Sites = sites.Select(s => new ExternalLoginSite { Id = s.Id, Origin = s.Origin, Providers = s.Providers }).ToArray()
        });
        if (sites.SelectMany(s => s.Providers).Any(p => p.ClientId?.Length > 256 || p.ClientIdReference?.Length > 256 || p.ClientSecretReference.Length > 256 || p.Authority.Length > 2048))
        {
            throw new ArgumentException("Provider settings exceed their bounds.");
        }
    }

    /// <summary>
    /// Applies visitor provider profile rules to the current operation.
    /// </summary>
    /// <param name="current">The current used for visitor provider profile rules.</param>
    /// <param name="sites">The sites used for visitor provider profile rules.</param>
    internal static ExternalLoginOptions Apply(ExternalLoginOptions current, VisitorProviderSite[] sites)
    {
        Validate(sites);
        var copy = JsonSerializer.Deserialize<ExternalLoginOptions>(JsonSerializer.Serialize(current))!;
        if (!copy.EnableLiveProviders || sites.Length != copy.Sites.Length || sites.Any(s => !copy.Sites.Any(c => c.Id == s.Id && c.Origin == s.Origin)))
        {
            throw new ArgumentException("Live providers require explicit opt-in and matching startup websites.");
        }

        foreach (var site in copy.Sites)
        {
            site.Providers = sites.Single(s => s.Id == site.Id).Providers;
        }

        return copy;
    }
}

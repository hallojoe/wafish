using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;

namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Identifies the site and provider identity associated with a visitor session.
/// </summary>
/// <param name="Site">The site included in this visitor session identity.</param>
/// <param name="Provider">The provider included in this visitor session identity.</param>
/// <param name="Issuer">The issuer included in this visitor session identity.</param>
/// <param name="Subject">The subject included in this visitor session identity.</param>
/// <param name="ProviderSession">The provider session included in this visitor session identity.</param>
/// <param name="IssuedMilliseconds">The issued in milliseconds.</param>
internal sealed record VisitorSessionIdentity(string Site, string Provider, string Issuer, string Subject, string? ProviderSession, long IssuedMilliseconds)
{
    internal const string IssuerKey = ".wafish-issuer";
    internal const string SubjectKey = ".wafish-subject";
    internal const string ProviderSessionKey = ".wafish-provider-session";
    internal const string IssuedKey = ".wafish-identity-issued";

    /// <summary>
    /// Handles digest visitor session identity.
    /// </summary>
    /// <param name="values">The values used for visitor session identity.</param>
    internal static string Digest(params string?[] values) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
    internal string SubjectIndex => Digest("subject", Site, Provider, Issuer, Subject);
    internal string? SessionIndex => ProviderSession == null ? null : Digest("session", Site, Provider, Issuer, ProviderSession);
    internal string? CombinedIndex => ProviderSession == null ? null : Digest("subject-session", Site, Provider, Issuer, Subject, ProviderSession);
    internal string? Account { get; init; }
    internal string[] Indexes => [SubjectIndex, .. ProviderSession == null ? Array.Empty<string>() : new[] { SessionIndex!, CombinedIndex! }, .. Account == null ? Array.Empty<string>() : new[] { Digest("account", Site, Account) }];

    /// <summary>
    /// Checks the conditions for value visitor session identity.
    /// </summary>
    /// <param name="value">The value used for visitor session identity.</param>
    /// <param name="max">The max used for visitor session identity.</param>
    internal static bool Value(string? value, int max = 256) => value is { Length: > 0 } && value.Length <= max && !value.Any(char.IsControl);

    /// <summary>
    /// Handles single visitor session identity.
    /// </summary>
    /// <param name="principal">The principal whose identity and claims are used by this operation.</param>
    /// <param name="type">The type used for visitor session identity.</param>
    internal static string? Single(ClaimsPrincipal principal, string type)
    {
        var values = principal.FindAll(type).Take(2).Select(claim => claim.Value).ToArray();
        if (values.Length > 1)
        {
            throw new InvalidOperationException("Ambiguous visitor identity.");
        }

        return values.SingleOrDefault();
    }

    /// <summary>
    /// Creates a value from the supplied ticket.
    /// </summary>
    /// <param name="ticket">The ticket used for visitor session identity.</param>
    /// <param name="catalog">The catalog used for visitor session identity.</param>
    /// <param name="clock">The clock used to measure time and schedule delays.</param>
    internal static VisitorSessionIdentity FromTicket(AuthenticationTicket ticket, ExternalLoginCatalog catalog, TimeProvider clock)
    {
        var site = catalog.Site(ticket.Properties.Items.GetItem(RedisVisitorSessionStore.SiteKey) ?? "");
        var provider = site.Providers.SingleOrDefault(provider => provider.Id == ticket.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey) && provider.Enabled != false)
            ?? throw new InvalidOperationException("Unknown visitor provider.");
        var subject = Single(ticket.Principal, "sub");
        var issuer = ticket.Properties.Items.GetItem(IssuerKey) ?? Single(ticket.Principal, "iss");
        // Older tickets retain the validated issuer on claims. Synthetic host tickets can use the configured issuer.
        if (issuer == null)
        {
            var claimIssuer = ticket.Principal.FindFirst("sub")?.Issuer;
            issuer = Uri.TryCreate(claimIssuer, UriKind.Absolute, out var claimUri) && claimUri.Scheme == "https" ? claimIssuer :
                provider.Type == "GitHub" ? GitHubLoginAdapter.Issuer : provider.Authority;
        }

        var sid = ticket.Properties.Items.GetItem(ProviderSessionKey) ?? Single(ticket.Principal, "sid");
        if (!ticket.Principal.Identities.Any(identity => identity.IsAuthenticated) || !Value(subject) || !Value(issuer, 2048) || sid != null && !Value(sid) ||
            ticket.Properties.Items.GetItem(SubjectKey) is { } stored && stored != subject)
        {
            throw new InvalidOperationException("Invalid visitor identity.");
        }

        var issued = ticket.Properties.IssuedUtc?.ToUnixTimeMilliseconds() ?? clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (ticket.Properties.Items.GetItem(IssuedKey) is { } raw && (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out issued) || issued <= 0))
        {
            throw new InvalidOperationException("Invalid visitor identity timestamp.");
        }

        return new(site.Id, provider.Id, issuer!, subject!, sid, issued) { Account = ticket.Properties.Items.GetItem(VisitorAccounts.AccountRevisionKey) == null ? null : ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey) };
    }
}

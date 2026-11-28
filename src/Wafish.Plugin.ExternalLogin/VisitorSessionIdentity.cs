using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;

namespace Wafish.Plugin.ExternalLogin;

internal sealed record VisitorSessionIdentity(string Site, string Provider, string Issuer, string Subject, string? ProviderSession, long IssuedMilliseconds)
{
    internal const string IssuerKey = ".wafish-issuer";
    internal const string SubjectKey = ".wafish-subject";
    internal const string ProviderSessionKey = ".wafish-provider-session";
    internal const string IssuedKey = ".wafish-identity-issued";
    internal static string Digest(params string?[] values) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
    internal string SubjectIndex => Digest("subject", Site, Provider, Issuer, Subject);
    internal string? SessionIndex => ProviderSession == null ? null : Digest("session", Site, Provider, Issuer, ProviderSession);
    internal string? CombinedIndex => ProviderSession == null ? null : Digest("subject-session", Site, Provider, Issuer, Subject, ProviderSession);
    internal string? Account { get; init; }
    internal string[] Indexes => [SubjectIndex, .. ProviderSession == null ? Array.Empty<string>() : new[] { SessionIndex!, CombinedIndex! }, .. Account == null ? Array.Empty<string>() : new[] { Digest("account", Site, Account) }];
    internal static bool Value(string? value, int max = 256) => value is { Length: > 0 } && value.Length <= max && !value.Any(char.IsControl);
    internal static string? Single(ClaimsPrincipal principal, string type)
    {
        var values = principal.FindAll(type).Take(2).Select(claim => claim.Value).ToArray();
        if (values.Length > 1) throw new InvalidOperationException("Ambiguous visitor identity.");
        return values.SingleOrDefault();
    }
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
            throw new InvalidOperationException("Invalid visitor identity.");
        var issued = ticket.Properties.IssuedUtc?.ToUnixTimeMilliseconds() ?? clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (ticket.Properties.Items.GetItem(IssuedKey) is { } raw && (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out issued) || issued <= 0))
            throw new InvalidOperationException("Invalid visitor identity timestamp.");
        return new(site.Id, provider.Id, issuer!, subject!, sid, issued) { Account = ticket.Properties.Items.GetItem(VisitorAccounts.AccountRevisionKey) == null ? null : ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey) };
    }
}

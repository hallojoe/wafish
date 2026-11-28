using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Storage;
namespace Wafish.Plugin.ExternalLogin;

internal static class VisitorAccountLinking
{
    internal const string LinkKey = ".wafish-account-link";
    internal const string Page = ExternalLoginRuntime.Prefix + "/account";
    internal static bool IsGoogle(ExternalLoginProvider provider) => provider.Type == "Oidc" &&
        string.Equals(new Uri(provider.Authority).IdnHost.TrimEnd('.'), "accounts.google.com", StringComparison.OrdinalIgnoreCase);
    internal static long AuthenticationTime(ExternalLoginProvider provider, System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock)
    {
        if (!IsGoogle(provider)) return clock.GetUtcNow().ToUnixTimeSeconds();
        var claims = principal.FindAll("auth_time").Take(2).ToArray();
        return claims.Length == 1 && long.TryParse(claims[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
            value > 0 && value <= clock.GetUtcNow().ToUnixTimeSeconds() ? value : 0;
    }
    internal static bool Recent(VisitorSession session, TimeProvider clock, ExternalLoginSite site) =>
        site.Providers.Any(provider => provider.Id == session.Ticket.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey) && provider.Enabled != false &&
            (!IsGoogle(provider) || AuthenticationTime(provider, session.Ticket.Principal, clock) >= clock.GetUtcNow().ToUnixTimeSeconds() - 300)) &&
        long.TryParse(session.Ticket.Properties.Items.GetItem(VisitorAccounts.AuthenticatedKey), NumberStyles.None, CultureInfo.InvariantCulture, out var authenticated) &&
        authenticated <= clock.GetUtcNow().ToUnixTimeSeconds() && clock.GetUtcNow().ToUnixTimeSeconds() - authenticated <= 300;
    internal static async Task CompleteAsync(TicketReceivedContext context, ExternalLoginCatalog catalog, ExternalLoginSite site)
    {
        context.HandleResponse(); context.Response.Headers.CacheControl = "no-store";
        var http = context.HttpContext; var services = http.RequestServices; var sessions = services.GetRequiredService<RedisVisitorSessionStore>();
        var clock = services.GetRequiredService<TimeProvider>();
        var provider = site.Providers.SingleOrDefault(candidate => candidate.Enabled != false &&
            candidate.Id == context.Properties!.Items.GetItem(RedisVisitorSessionStore.ProviderKey));
        if (!site.EnableAccountLinking || provider == null) { context.Response.StatusCode = 403; return; }
        if (IsGoogle(provider) && AuthenticationTime(provider, context.Principal!, clock) < clock.GetUtcNow().ToUnixTimeSeconds() - 300)
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsync("Google authentication is too old or unavailable. Sign out of Google, sign in again, and restart linking.");
            return;
        }
        var intent = await sessions.ConsumeLinkAsync(context.Properties!.Items.GetItem(LinkKey) ?? "");
        if (intent == null || intent.Site != site.Origin || intent.Provider != context.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey))
        { context.Response.StatusCode = 400; return; }
        var cookie = await http.AuthenticateAsync(ExternalLoginCatalog.CookieScheme(site.Id));
        var original = await sessions.ReadAsync(intent.Session);
        if (!cookie.Succeeded || cookie.Properties?.Items.GetItem(RedisVisitorSessionStore.SessionKey) != intent.Session || original == null ||
            original.Ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey) != intent.Account || !Recent(original, clock, site))
        { context.Response.StatusCode = 403; return; }
        var identity = VisitorSessionIdentity.FromTicket(new(context.Principal!, context.Properties, context.Scheme.Name), catalog, clock);
        var mutation = new VisitorAccountMutation(Guid.NewGuid().ToString("N"), VisitorAccountMutationKind.Link, site.Origin, intent.Account, intent.Revision,
            new(site.Origin, identity.Provider, identity.Issuer, identity.Subject));
        var result = await services.GetRequiredService<VisitorAccountCoordinator>().ChangeAsync(site.Id, mutation, http.RequestAborted);
        if (result?.Outcome != VisitorAccountMutationOutcome.Applied)
        { context.Response.StatusCode = 409; await context.Response.WriteAsync("Account linking was rejected. Sign in again to review your account."); return; }
        await http.SignOutAsync(ExternalLoginCatalog.CookieScheme(site.Id));
        context.Response.StatusCode = 303; context.Response.Headers.Location = Page;
    }
}

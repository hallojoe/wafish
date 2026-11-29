using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Storage;
namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Applies the rules that associate a provider identity with a visitor account.
/// </summary>
internal static class VisitorAccountLinking
{
    internal const string LinkKey = ".wafish-account-link";
    internal const string Page = ExternalLoginRuntime.Prefix + "/account";

    /// <summary>
    /// Tests for the google condition.
    /// </summary>
    /// <param name="provider">The provider used for visitor account linking.</param>
    internal static bool IsGoogle(ExternalLoginProvider provider) => provider.Type == "Oidc" &&
        string.Equals(new Uri(provider.Authority).IdnHost.TrimEnd('.'), "accounts.google.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Handles authentication time.
    /// </summary>
    /// <param name="provider">The provider used for visitor account linking.</param>
    /// <param name="principal">The principal used for visitor account linking.</param>
    /// <param name="clock">The clock used to measure time and schedule delays.</param>
    internal static long AuthenticationTime(ExternalLoginProvider provider, System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock)
    {
        if (!IsGoogle(provider))
        {
            return clock.GetUtcNow().ToUnixTimeSeconds();
        }

        var claims = principal.FindAll("auth_time").Take(2).ToArray();
        return claims.Length == 1 && long.TryParse(claims[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
            value > 0 && value <= clock.GetUtcNow().ToUnixTimeSeconds() ? value : 0;
    }

    /// <summary>
    /// Checks the conditions for recent visitor account linking.
    /// </summary>
    /// <param name="session">The session used for visitor account linking.</param>
    /// <param name="clock">The clock used to measure time and schedule delays.</param>
    /// <param name="site">The site used for visitor account linking.</param>
    internal static bool Recent(VisitorSession session, TimeProvider clock, ExternalLoginSite site) =>
        site.Providers.Any(provider => provider.Id == session.Ticket.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey) && provider.Enabled != false &&
            (!IsGoogle(provider) || AuthenticationTime(provider, session.Ticket.Principal, clock) >= clock.GetUtcNow().ToUnixTimeSeconds() - 300)) &&
        long.TryParse(session.Ticket.Properties.Items.GetItem(VisitorAccounts.AuthenticatedKey), NumberStyles.None, CultureInfo.InvariantCulture, out var authenticated) &&
        authenticated <= clock.GetUtcNow().ToUnixTimeSeconds() && clock.GetUtcNow().ToUnixTimeSeconds() - authenticated <= 300;

    /// <summary>
    /// Handles complete visitor account linking.
    /// </summary>
    /// <param name="context">The context used for visitor account linking.</param>
    /// <param name="catalog">The catalog used for visitor account linking.</param>
    /// <param name="site">The site used for visitor account linking.</param>
    internal static async Task CompleteAsync(TicketReceivedContext context, ExternalLoginCatalog catalog, ExternalLoginSite site)
    {
        context.HandleResponse();
        context.Response.Headers.CacheControl = "no-store";
        var http = context.HttpContext;
        var services = http.RequestServices;
        var sessions = services.GetRequiredService<RedisVisitorSessionStore>();
        var clock = services.GetRequiredService<TimeProvider>();
        var provider = site.Providers.SingleOrDefault(candidate => candidate.Enabled != false &&
            candidate.Id == context.Properties!.Items.GetItem(RedisVisitorSessionStore.ProviderKey));
        if (!site.EnableAccountLinking || provider == null)
        {
            context.Response.StatusCode = 403;
            return;
        }

        var authenticationTime = AuthenticationTime(provider, context.Principal!, clock);
        if (IsGoogle(provider) && authenticationTime < clock.GetUtcNow().ToUnixTimeSeconds() - 300)
        {
            await RejectAsync(context.HttpContext, 403, authenticationTime == 0
                ? "Google did not provide valid authentication-time proof. Account linking is unavailable. Contact the site operator."
                : "Google authentication is too old. Use a private browser window. Sign in with your first provider, then link Google with a fresh Google sign-in.");
            return;
        }

        var intent = await sessions.ConsumeLinkAsync(context.Properties!.Items.GetItem(LinkKey) ?? "");
        if (intent == null || intent.Site != site.Origin || intent.Provider != context.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey))
        {
            context.Response.StatusCode = 400;
            return;
        }

        var cookie = await http.AuthenticateAsync(ExternalLoginCatalog.CookieScheme(site.Id));
        var original = await sessions.ReadAsync(intent.Session);
        if (!cookie.Succeeded || cookie.Properties?.Items.GetItem(RedisVisitorSessionStore.SessionKey) != intent.Session || original == null ||
            original.Ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey) != intent.Account || !Recent(original, clock, site))
        {
            context.Response.StatusCode = 403;
            return;
        }

        var identity = VisitorSessionIdentity.FromTicket(new(context.Principal!, context.Properties, context.Scheme.Name), catalog, clock);
        var mutation = new VisitorAccountMutation(Guid.NewGuid().ToString("N"), VisitorAccountMutationKind.Link, site.Origin, intent.Account, intent.Revision,
            new(site.Origin, identity.Provider, identity.Issuer, identity.Subject));
        var result = await services.GetRequiredService<VisitorAccountCoordinator>().ChangeAsync(site.Id, mutation, http.RequestAborted);
        if (result?.Outcome != VisitorAccountMutationOutcome.Applied)
        {
            await RejectAsync(http, 409, result?.Outcome == VisitorAccountMutationOutcome.AlreadyLinked
                ? "This login method is already linked to your account. Sign in again to continue."
                : "Account linking was rejected. Your account may have changed, or this login method belongs to another account. Sign in again to review your account.");
            return;
        }
        await http.SignOutAsync(ExternalLoginCatalog.CookieScheme(site.Id));
        context.Response.StatusCode = 303;
        context.Response.Headers.Location = Page;
    }

    /// <summary>
    /// Rejects the supplied visitor account linking.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="status">The status used for visitor account linking.</param>
    /// <param name="message">The diagnostic or user-facing text to report.</param>
    private static Task RejectAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        return context.Response.WriteAsync("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Account linking</title><main><h1>Account linking stopped</h1><p>" +
            WebUtility.HtmlEncode(message) + "</p><a href=\"" + Page + "\">Return to your account</a></main></html>", context.RequestAborted);
    }
}

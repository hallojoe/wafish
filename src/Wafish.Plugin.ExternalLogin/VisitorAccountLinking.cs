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
    // Google's documented prompts do not include the reauthentication challenge used for linking.
    internal static bool Supported(ExternalLoginProvider provider) => provider.Type != "Oidc" ||
        !string.Equals(new Uri(provider.Authority).Host, "accounts.google.com", StringComparison.OrdinalIgnoreCase);
    internal static bool SupportedSession(ExternalLoginSite site, VisitorSession session) =>
        site.Providers.Any(provider => provider.Id == session.Ticket.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey) && Supported(provider));
    internal static bool Recent(VisitorSession session, TimeProvider clock) =>
        long.TryParse(session.Ticket.Properties.Items.GetItem(VisitorAccounts.AuthenticatedKey), NumberStyles.None, CultureInfo.InvariantCulture, out var authenticated) &&
        authenticated <= clock.GetUtcNow().ToUnixTimeSeconds() && clock.GetUtcNow().ToUnixTimeSeconds() - authenticated <= 300;
    internal static async Task CompleteAsync(TicketReceivedContext context, ExternalLoginCatalog catalog, ExternalLoginSite site)
    {
        context.HandleResponse(); context.Response.Headers.CacheControl = "no-store";
        var http = context.HttpContext; var services = http.RequestServices; var sessions = services.GetRequiredService<RedisVisitorSessionStore>();
        var clock = services.GetRequiredService<TimeProvider>();
        if (!site.EnableAccountLinking || !site.Providers.Any(provider =>
            provider.Id == context.Properties!.Items.GetItem(RedisVisitorSessionStore.ProviderKey) && Supported(provider)))
        { context.Response.StatusCode = 403; return; }
        var intent = await sessions.ConsumeLinkAsync(context.Properties!.Items.GetItem(LinkKey) ?? "");
        if (intent == null || intent.Site != site.Origin || intent.Provider != context.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey))
        { context.Response.StatusCode = 400; return; }
        var cookie = await http.AuthenticateAsync(ExternalLoginCatalog.CookieScheme(site.Id));
        var original = await sessions.ReadAsync(intent.Session);
        if (!cookie.Succeeded || cookie.Properties?.Items.GetItem(RedisVisitorSessionStore.SessionKey) != intent.Session || original == null ||
            original.Ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey) != intent.Account || !Recent(original, clock) || !SupportedSession(site, original))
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

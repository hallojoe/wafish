using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Storage;
namespace Wafish.Plugin.ExternalLogin;

public sealed partial class ExternalLoginRuntime
{
    private static readonly FormOptions AccountForm = new() { ValueCountLimit = 5, ValueLengthLimit = 8192, KeyLengthLimit = 32, BufferBodyLengthLimit = 32768 };

    /// <summary>
    /// Checks the conditions for handle account.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="site">The site used for external login runtime.</param>
    /// <param name="path">The path used for external login runtime.</param>
    private async Task<bool> HandleAccountAsync(HttpContext context, ExternalLoginSite site, string path)
    {
        if (!path.StartsWith(VisitorAccountLinking.Page, StringComparison.Ordinal))
        {
            return false;
        }

        if (!site.EnableAccountLinking || path is not (VisitorAccountLinking.Page or VisitorAccountLinking.Page + "/link" or VisitorAccountLinking.Page + "/unlink"))
        {
            context.Response.StatusCode = 404;
            return true;
        }

        var viewing = path == VisitorAccountLinking.Page;
        if (viewing ? !HttpMethods.IsGet(context.Request.Method) : !HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.StatusCode = 405;
            return true;
        }

        var session = await AuthenticateAsync(context, site);
        if (session == null)
        {
            if (viewing)
            {
                context.Response.Redirect(Prefix + "/login?returnUrl=" + Uri.EscapeDataString(VisitorAccountLinking.Page));
            }
            else
            {
                context.Response.StatusCode = 401;
            }

            return true;
        }
        try
        {
            var account = session.Ticket.Properties.Items.GetItem(VisitorAccounts.AccountKey)!;
            var coordinator = context.RequestServices.GetRequiredService<VisitorAccountCoordinator>();
            var snapshot = await coordinator.ReadAsync(site.Origin, account, context.RequestAborted);
            if (snapshot == null || snapshot.Account.Site != site.Origin || snapshot.Account.Id != account)
            {
                context.Response.StatusCode = 401;
                return true;
            }

            var recent = VisitorAccountLinking.Recent(session, _clock, site);
            if (viewing)
            {
                await AccountPageAsync(context, site, session, snapshot, recent);
                return true;
            }
            if (!recent || context.Request.Headers.Origin.Count != 1 || context.Request.Headers.Origin[0] != site.Origin || !FormType(context.Request))
            {
                context.Response.StatusCode = 403;
                return true;
            }

            var form = await context.Request.ReadFormAsync(AccountForm, context.RequestAborted);
            var expectedCsrf = session.Ticket.Properties.Items.GetItem(CsrfKey);
            var csrf = form["csrfToken"];
            if (expectedCsrf?.Length != 64 || csrf.Count != 1 || csrf[0]?.Length != 64 ||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expectedCsrf), Encoding.ASCII.GetBytes(csrf[0]!)) ||
                form["consent"].Count != 1 || form["consent"][0] != "yes")
            {
                context.Response.StatusCode = 403;
                return true;
            }
            if (form["revision"].Count != 1 || !long.TryParse(form["revision"][0], NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision != snapshot.Account.Revision)
            {
                context.Response.StatusCode = 409;
                return true;
            }
            if (path.EndsWith("/link", StringComparison.Ordinal))
            {
                var provider = form["provider"].Count == 1 ? site.Providers.SingleOrDefault(p => p.Id == form["provider"][0] && p.Enabled != false) : null;
                if (provider == null)
                {
                    context.Response.StatusCode = 400;
                    return true;
                }

                var intent = new VisitorLinkIntent(session.Key, site.Origin, account, provider.Id, revision, _clock.GetUtcNow().AddMinutes(5).ToUnixTimeSeconds());
                var nonce = await _sessions.CreateLinkAsync(intent);
                var properties = new AuthenticationProperties { RedirectUri = VisitorAccountLinking.Page };
                properties.Items[VisitorAccountLinking.LinkKey] = nonce;
                properties.Items[RedisVisitorSessionStore.SiteKey] = site.Id;
                properties.Items[RedisVisitorSessionStore.ProviderKey] = provider.Id;
                properties.Items[".wafish-profile"] = _catalog.Stamp(site.Id, provider.Id);
                if (context.RequestServices.GetService<VisitorProviderManager>() is { } providers)
                {
                    await providers.ChallengeAsync(context, site.Id, provider.Id, properties);
                }
                else
                {
                    await context.ChallengeAsync(ExternalLoginCatalog.OidcScheme(site.Id, provider.Id), properties);
                }

                return true;
            }
            if (form["identity"].Count != 1 || snapshot.Identities.Length <= 1)
            {
                context.Response.StatusCode = 409;
                return true;
            }

            var identity = JsonSerializer.Deserialize<VisitorIdentity>(WebEncoders.Base64UrlDecode(form["identity"][0]!));
            if (identity == null || !snapshot.Identities.Contains(identity))
            {
                context.Response.StatusCode = 400;
                return true;
            }

            var result = await coordinator.ChangeAsync(site.Id, new(Guid.NewGuid().ToString("N"), VisitorAccountMutationKind.Unlink, site.Origin, account, revision, identity), context.RequestAborted);
            if (result?.Outcome != VisitorAccountMutationOutcome.Applied)
            {
                context.Response.StatusCode = 409;
                return true;
            }
            await context.SignOutAsync(ExternalLoginCatalog.CookieScheme(site.Id));
            context.Response.StatusCode = 303;
            context.Response.Headers.Location = VisitorAccountLinking.Page;
            return true;
        }
        catch (Exception error) when (error is InvalidDataException or FormatException or JsonException or ArgumentException)
        {
            context.Response.StatusCode = 400;
            return true;
        }
        catch (System.Data.Common.DbException)
        {
            context.Response.StatusCode = 503;
            return true;
        }
    }

    /// <summary>
    /// Handles account page.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="site">The site used for external login runtime.</param>
    /// <param name="session">The session used for external login runtime.</param>
    /// <param name="snapshot">The snapshot used for external login runtime.</param>
    /// <param name="recent">The recent used for external login runtime.</param>
    private static async Task AccountPageAsync(HttpContext context, ExternalLoginSite site, VisitorSession session, VisitorAccountSnapshot snapshot, bool recent)
    {
        // OAuth form submissions can redirect to HTTPS provider pages. All rendered form actions remain local.
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'self' https:";

        static string Html(string? value) => WebUtility.HtmlEncode(value ?? "");

        static string Hidden(string name, string value) => "<input type=\"hidden\" name=\"" + name + "\" value=\"" + Html(value) + "\">";
        var fields = Hidden("csrfToken", session.Ticket.Properties.Items.GetItem(CsrfKey)!) + Hidden("revision", snapshot.Account.Revision.ToString(CultureInfo.InvariantCulture));
        var html = new StringBuilder("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Your account</title><main><h1>Your account</h1><h2>Linked login methods</h2><ul>");

        foreach (var identity in snapshot.Identities)
        {
            html.Append("<li>").Append(Html(identity.Provider)).Append(": ").Append(Html(identity.Subject));
            if (recent && snapshot.Identities.Length > 1)
            {
                html.Append("<form method=\"post\" action=\"").Append(VisitorAccountLinking.Page).Append("/unlink\">").Append(fields)
                    .Append(Hidden("identity", WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(identity))))
                    .Append("<label><input type=\"checkbox\" name=\"consent\" value=\"yes\" required>Remove this login method</label><button>Unlink ").Append(Html(identity.Provider)).Append("</button></form>");
            }

            html.Append("</li>");
        }

        html.Append("</ul><p>Account changes sign out all sessions for this account. The final login method cannot be removed.</p>");
        if (!recent)
        {
            html.Append("<p>Sign in again before changing login methods. Google must provide proof of authentication within the last five minutes. Account selection alone is insufficient. If Google cannot provide this proof, contact the site operator.</p><a href=\"").Append(Prefix).Append("/login?returnUrl=").Append(Uri.EscapeDataString(VisitorAccountLinking.Page)).Append("\">Sign in again</a>");
        }
        else
        {
            html.Append("<h2>Link another login</h2>");

            foreach (var provider in site.Providers.Where(p => p.Enabled != false))
            {
                html.Append("<form method=\"post\" action=\"").Append(VisitorAccountLinking.Page).Append("/link\">").Append(fields).Append(Hidden("provider", provider.Id))
                    .Append("<label><input type=\"checkbox\" name=\"consent\" value=\"yes\" required>I agree to link this identity to my account</label><button>Link ")
                    .Append(Html(string.IsNullOrWhiteSpace(provider.DisplayName) ? provider.Id : provider.DisplayName)).Append("</button></form>");
            }
        }
        html.Append("</main></html>");
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(html.ToString(), context.RequestAborted);
    }
}

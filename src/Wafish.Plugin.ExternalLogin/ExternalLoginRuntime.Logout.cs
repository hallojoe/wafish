using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.IdentityModel.Tokens;

namespace Wafish.Plugin.ExternalLogin;

public sealed partial class ExternalLoginRuntime
{
    private static readonly FormOptions LogoutForm = new() { ValueCountLimit = 1, ValueLengthLimit = 16384, KeyLengthLimit = 64, BufferBodyLengthLimit = 65536 };

    /// <summary>
    /// Checks the conditions for handle logout.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="site">The site used for external login runtime.</param>
    /// <param name="path">The path used for external login runtime.</param>
    private async Task<bool> HandleLogoutAsync(HttpContext context, ExternalLoginSite site, string path)
    {
        var provider = site.Providers.SingleOrDefault(provider => provider.EnableBackchannelLogout && path == ExternalLoginCatalog.Backchannel(site.Id, provider.Id));
        if (provider != null)
        {
            if (!HttpMethods.IsPost(context.Request.Method))
            {
                context.Response.StatusCode = 405;
                context.Response.Headers.Allow = "POST";
                return true;
            }
            if (!FormType(context.Request))
            {
                context.Response.StatusCode = 415;
                return true;
            }
            try
            {
                var form = await context.Request.ReadFormAsync(LogoutForm, context.RequestAborted);
                if (form.Count != 1 || form["logout_token"].Count != 1)
                {
                    throw new SecurityTokenException("Invalid logout form.");
                }

                var token = await VisitorLogoutTokenValidator.ValidateAsync(form["logout_token"].ToString(),
                    _oidc.Get(ExternalLoginCatalog.OidcScheme(site.Id, provider.Id)), _clock, context.RequestAborted);
                var revoked = await _sessions.RevokeProviderAsync(site.Id, provider.Id, token.Issuer, token.Subject, token.Session, token.IssuedMilliseconds, token.TokenId);
                context.Response.StatusCode = revoked < 0 ? 400 : 200;
                Count(revoked < 0 ? "logout_replay" : "backchannel_logout");
            }
            catch (Exception error) when (error is SecurityTokenException or JsonException or FormatException or ArgumentException or InvalidDataException)
            {
                context.Response.StatusCode = 400;
                Count("logout_invalid");
            }

            return true;
        }
        if (path != Prefix + "/logout" && path != Prefix + "/logout/all" && path != Prefix + "/logout/provider")
        {
            return false;
        }

        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.StatusCode = 405;
            context.Response.Headers.Allow = "POST";
            return true;
        }

        var session = await AuthenticateAsync(context, site);
        if (session == null)
        {
            context.Response.StatusCode = 401;
            return true;
        }
        if (!await LogoutCsrfAsync(context, site, session))
        {
            context.Response.StatusCode = 403;
            return true;
        }
        if (path == Prefix + "/logout/all")
        {
            await _sessions.RevokeIdentityAsync(session);
        }
        else
        {
            await _sessions.RemoveAsync(session.Key);
        }

        await context.SignOutAsync(ExternalLoginCatalog.CookieScheme(site.Id));
        context.Response.StatusCode = 204;
        Count(path.EndsWith("/all", StringComparison.Ordinal) ? "logout_all" : "logout");
        if (path != Prefix + "/logout/provider")
        {
            return true;
        }

        provider = site.Providers.Single(candidate => candidate.Id == session.Ticket.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey));
        if (provider.Type != "Oidc" || !provider.EnableProviderLogout)
        {
            return true;
        }

        var hint = session.Ticket.Properties.GetTokenValue("id_token");
        if (hint is not { Length: > 0 and <= 16384 })
        {
            return true;
        }

        try
        {
            var properties = new AuthenticationProperties { RedirectUri = site.Origin + "/" };
            properties.Items[".wafish-logout-hint"] = hint;
            if (context.RequestServices.GetService<VisitorProviderManager>() is { } providers)
            {
                await providers.SignOutAsync(context, site.Id, provider.Id, properties);
            }
            else
            {
                await context.SignOutAsync(ExternalLoginCatalog.OidcScheme(site.Id, provider.Id), properties);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !context.RequestAborted.IsCancellationRequested)
        {
            // Preserve the completed local logout, including its expired cookie, if the provider is unavailable.
            if (context.Response.HasStarted)
            {
                throw;
            }

            context.Response.StatusCode = 204;
            context.Response.Headers.Remove("Location");
            Count("provider_logout_unavailable");
        }

        return true;
    }

    /// <summary>
    /// Checks the conditions for form type.
    /// </summary>
    /// <param name="request">The incoming HTTP request to inspect.</param>
    private static bool FormType(HttpRequest request) => System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(request.ContentType, out var type) &&
        type.MediaType?.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) == true &&
        (string.IsNullOrEmpty(type.CharSet) || type.CharSet.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Checks the conditions for logout csrf.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="site">The site used for external login runtime.</param>
    /// <param name="session">The session used for external login runtime.</param>
    private static async Task<bool> LogoutCsrfAsync(HttpContext context, ExternalLoginSite site, VisitorSession session)
    {
        if (CsrfValid(context, site, session))
        {
            return true;
        }

        if (context.Request.Headers.ContainsKey(CsrfHeader) || !FormType(context.Request) || context.Request.Headers.Origin.Count != 1 || context.Request.Headers.Origin[0] != site.Origin)
        {
            return false;
        }

        try
        {
            var form = await context.Request.ReadFormAsync(LogoutForm, context.RequestAborted);
            var actual = form["csrfToken"];
            var expected = session.Ticket.Properties.Items.GetItem(CsrfKey);
            return form.Count == 1 && expected is { Length: 64 } && actual.Count == 1 && actual[0]?.Length == 64 &&
                CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual[0]!));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}

using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Adapts GitHub visitor authentication to the gateway's provider integration.
/// </summary>
internal static class GitHubLoginAdapter
{
    internal const string Issuer = "https://github.com";

    /// <summary>
    /// Registers git hub login adapter so callers can use it.
    /// </summary>
    /// <param name="authentication">The authentication used for git hub login adapter.</param>
    /// <param name="site">The site used for git hub login adapter.</param>
    /// <param name="provider">The provider used for git hub login adapter.</param>
    /// <param name="catalog">The catalog used for git hub login adapter.</param>
    /// <param name="protection">The protection used for git hub login adapter.</param>
    /// <param name="clientId">The client ID used for git hub login adapter.</param>
    /// <param name="clientSecret">The client secret used for git hub login adapter.</param>
    internal static void Register(AuthenticationBuilder authentication, ExternalLoginSite site,
        ExternalLoginProvider provider, ExternalLoginCatalog catalog, IDataProtectionProvider protection,
        string clientId, string clientSecret)
    {
        var name = ExternalLoginCatalog.OidcScheme(site.Id, provider.Id);
        authentication.AddOAuth(name, _ => { });
        authentication.Services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions>>(
            new VisitorProviderOptionsSetup<Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions>(name,
                oauth => Configure(oauth, site, provider, catalog, protection, clientId, clientSecret)));
    }

    /// <summary>
    /// Configures git hub login adapter for the host.
    /// </summary>
    /// <param name="oauth">The OAuth used for git hub login adapter.</param>
    /// <param name="site">The site used for git hub login adapter.</param>
    /// <param name="provider">The provider used for git hub login adapter.</param>
    /// <param name="catalog">The catalog used for git hub login adapter.</param>
    /// <param name="protection">The protection used for git hub login adapter.</param>
    /// <param name="clientId">The client ID used for git hub login adapter.</param>
    /// <param name="clientSecret">The client secret used for git hub login adapter.</param>
    /// <param name="stamp">The optional stamp for this operation.</param>
    internal static void Configure(Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions oauth, ExternalLoginSite site,
        ExternalLoginProvider provider, ExternalLoginCatalog catalog, IDataProtectionProvider protection,
        string clientId, string clientSecret, string? stamp = null)
    {
        oauth.ClientId = clientId;
        oauth.ClientSecret = clientSecret;
        oauth.SignInScheme = ExternalLoginCatalog.CookieScheme(site.Id);
        oauth.CallbackPath = ExternalLoginCatalog.Callback(site.Id, provider.Id);
        oauth.AuthorizationEndpoint = Issuer + "/login/oauth/authorize";
        oauth.TokenEndpoint = Issuer + "/login/oauth/access_token";
        oauth.UserInformationEndpoint = "https://api.github.com/user";
        oauth.UsePkce = true;
        oauth.SaveTokens = false;
        oauth.ClaimsIssuer = Issuer;
        oauth.DataProtectionProvider = protection;
        oauth.BackchannelTimeout = TimeSpan.FromSeconds(10);
        oauth.BackchannelHttpHandler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        oauth.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            // The runtime validates the exact site origin before issuing a challenge.
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        // State is protected after challenge properties have been set by the runtime.
        oauth.Events.OnCreatingTicket = async context =>
        {
            if (ExternalLoginRuntime.Origin(context.Request) != site.Origin ||
                !string.Equals(context.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Invalid GitHub authentication response.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, oauth.UserInformationEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.AccessToken);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd("Wafish-ExternalLogin/1.0");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.HttpContext.RequestAborted);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await context.Backchannel.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(65536, deadline.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
            var root = json.RootElement;
            if (!root.TryGetProperty("id", out var id) || !id.TryGetInt64(out var numericId) || numericId <= 0)
            {
                throw new InvalidOperationException("GitHub did not return a stable identity.");
            }

            var subject = numericId.ToString(CultureInfo.InvariantCulture);
            var name = root.TryGetProperty("name", out var display) && display.ValueKind == JsonValueKind.String ? display.GetString() : null;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = root.TryGetProperty("login", out var login) && login.ValueKind == JsonValueKind.String ? login.GetString() : subject;
            }

            if (name?.Length > 256)
            {
                throw new InvalidOperationException("GitHub display name exceeds the limit.");
            }

            var githubLogin = root.TryGetProperty("login", out var handle) && handle.ValueKind == JsonValueKind.String
                ? handle.GetString() : null;
            context.Principal = new ClaimsPrincipal(new ClaimsIdentity([
                new("sub", subject, ClaimValueTypes.String, Issuer),
                new(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, Issuer),
                new("name", name ?? subject, ClaimValueTypes.String, Issuer),
                new("iss", Issuer, ClaimValueTypes.String, Issuer)
            ], context.Scheme.Name, "name", ClaimTypes.Role));
            if (githubLogin is { Length: > 0 and <= 39 } && githubLogin.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                ((ClaimsIdentity)context.Principal.Identity!).AddClaim(new("github_login", githubLogin, ClaimValueTypes.String, Issuer));
            }
        };
        oauth.Events.OnTicketReceived = async context =>
        {
            if (ExternalLoginRuntime.Origin(context.Request) != site.Origin ||
                context.Properties?.Items.GetItem(RedisVisitorSessionStore.SiteKey) != site.Id ||
                context.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey) != provider.Id ||
                !catalog.Accepts(site.Id, provider.Id, context.Properties.Items.GetItem(".wafish-profile")) ||
                !ExternalLoginRuntime.VisitorReturn(site, context.ReturnUri))
            {
                ExternalLoginRuntime.RejectTicket(context);
            }
            else
            {
                await VisitorAccounts.AssignAsync(context, catalog, site);
                if (context.Result == null)
                {
                    ExternalLoginRuntime.Count("login_succeeded");
                }
            }
        };
        oauth.Events.OnRemoteFailure = async context =>
        {
            ExternalLoginRuntime.Count("login_failed");
            context.HandleResponse();
            context.Response.StatusCode = 400;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsync("Authentication failed. Start a new login.");
        };
    }
}

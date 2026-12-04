using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Wafish.Plugin.ExternalLogin;

/// <summary>
/// Verifies git hub login behavior in the regression runner.
/// </summary>
internal static class GitHubLoginChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="value">The value used for git hub login.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool value, string message) => ClaimsTransformChecks.Check(value, message);

    /// <summary>
    /// Handles profile git hub login.
    /// </summary>
    /// <param name="directory">The directory used for git hub login.</param>
    internal static ExternalLoginOptions Profile(string directory)
    {
        var options = ExternalLoginChecks.Options(directory);
        options.Namespace = "github-test-" + Guid.NewGuid().ToString("N");
        options.Sites[0].Providers = [new() { Id = "github", Type = "GitHub", ClientIdReference = "GITHUB_CLIENT_ID", ClientSecretReference = "GITHUB_CLIENT_SECRET" }];
        options.Sites[0].ApiTargets = [];
        return options;
    }

    /// <summary>
    /// Handles configuration git hub login.
    /// </summary>
    /// <param name="options">The options used for git hub login.</param>
    /// <param name="redis">The Redis used for git hub login.</param>
    internal static IConfiguration Configuration(ExternalLoginOptions options, string redis) => new ConfigurationBuilder()
        .AddJsonStream(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { Gateway = new { ExternalLogin = options } })))
        .AddInMemoryCollection(new Dictionary<string, string?> { ["GITHUB_CLIENT_ID"] = "test-client", ["GITHUB_CLIENT_SECRET"] = "test-secret", ["Secrets:Redis"] = redis }).Build();

    /// <summary>
    /// Runs the regression scenarios for git hub login.
    /// </summary>
    /// <param name="run">The run used for git hub login.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("GitHub login: provider validation and explicit credential references", () =>
        {
            var profile = Profile(Path.GetTempPath());
            Check(new ExternalLoginCatalog(profile).Site("website").Providers[0].Scopes.Length == 0, "OIDC scopes leaked into GitHub.");

            foreach (var mutate in new Action<ExternalLoginProvider>[] {
                p => p.Type = "Other", p => p.Authority = "https://evil.test", p => p.Scopes = ["repo"],
                p => p.ClientId = "ambiguous", p => p.ClientIdReference = null, p => p.ClientSecretReference = "" })
            {
                var invalid = Profile(Path.GetTempPath());
                mutate(invalid.Sites[0].Providers[0]);

                try
                {
                    _ = new ExternalLoginCatalog(invalid);
                    throw new Exception("Invalid GitHub configuration accepted.");
                }
                catch (ArgumentException)
                {
                }
            }

            return Task.CompletedTask;
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } redis)
        {
            return;
        }

        await run("GitHub login: PKCE, identity, callbacks, private tokens, and logout", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-github-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var profile = Profile(directory);
                var remote = new GitHubHandler();
                await using var fixture = await RedirectChecks.Fixture.Start(trustedForwarding: true, configure: services =>
                {
                    services.AddWafishExternalLogin(Configuration(profile, redis), new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    services.Configure<OAuthOptions>(ExternalLoginCatalog.OidcScheme("website", "github"), options => options.Backchannel = new HttpClient(remote));
                });
                fixture.Client.DefaultRequestHeaders.Host = "site.test";
                fixture.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

                async Task<(string State, string Cookies)> Challenge()
                {
                    using var response = await fixture.Client.GetAsync("/_wafish/auth/login/github?returnUrl=%2Flogged-in%2F");
                    Check(response.StatusCode == HttpStatusCode.Redirect, "GitHub challenge failed.");
                    var location = response.Headers.Location!;
                    var query = QueryHelpers.ParseQuery(location.Query);
                    Check(location.GetLeftPart(UriPartial.Path) == "https://github.com/login/oauth/authorize", "Wrong GitHub endpoint.");
                    Check(query["client_id"] == "test-client" && query["redirect_uri"] == "https://site.test/_wafish/auth/callback/website/github", "Client or callback mismatch.");
                    Check(query["code_challenge_method"] == "S256" && !query.ContainsKey("client_secret"), "PKCE missing or secret exposed.");
                    Check(!query.TryGetValue("scope", out var scopes) || scopes.Count == 0 || scopes.ToString().Length == 0, "Unexpected GitHub permissions.");
                    remote.Challenge = query["code_challenge"].ToString();
                    return (query["state"].ToString(), string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
                }

                async Task<HttpResponseMessage> Callback(string state, string cookies, string query = "code=test-code")
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, ExternalLoginCatalog.Callback("website", "github") + "?" + query + "&state=" + Uri.EscapeDataString(state));
                    request.Headers.Add("Cookie", cookies);
                    return await fixture.Client.SendAsync(request);
                }
                var first = await Challenge();
                using (var invalid = await Callback("invalid", first.Cookies))
                    Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid state accepted.");
                using (var noCookie = await Callback(first.State, "unrelated=value"))
                    Check(noCookie.StatusCode == HttpStatusCode.BadRequest, "Missing correlation accepted.");
                using (var denied = await Callback(first.State, first.Cookies, "error=access_denied"))
                    Check(denied.StatusCode == HttpStatusCode.BadRequest, "Denied consent accepted.");
                foreach (var malformed in new[] { "{}", "{\"id\":0}", "{\"id\":\"42\"}" })
                {
                    remote.User = malformed;
                    var bad = await Challenge();
                    using var response = await Callback(bad.State, bad.Cookies, "code=" + Guid.NewGuid());
                    Check(response.StatusCode == HttpStatusCode.BadRequest, "Unverified GitHub identity accepted.");
                }

                remote.User = "{\"id\":42,\"login\":\"octocat\",\"name\":\"Octo Cat\"}";
                var login = await Challenge();
                using var completed = await Callback(login.State, login.Cookies);
                Check(completed.StatusCode == HttpStatusCode.Redirect && completed.Headers.Location!.OriginalString == "/logged-in/", "GitHub login failed.");
                var cookie = completed.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor-website="));
                Check(cookie.Contains("secure", StringComparison.OrdinalIgnoreCase) && cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase), "Unsafe visitor cookie.");
                var cookieOptions = fixture.App.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ExternalLoginCatalog.CookieScheme("website"));
                var handle = cookieOptions.TicketDataFormat.Unprotect(cookie.Split(';')[0].Split('=', 2)[1])!;
                var session = await cookieOptions.SessionStore!.RetrieveAsync(handle.Principal.FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")!.Value);
                Check(session!.Principal.FindFirst("sub")?.Value == "42" && session.Principal.Identity!.Name == "Octo Cat", "GitHub subject or name mapping failed.");
                Check(!session.Properties.GetTokens().Any(), "Provider tokens persisted in the visitor session.");
                using (var replay = await Callback(login.State, login.Cookies))
                    Check(replay.StatusCode == HttpStatusCode.BadRequest, "Authorization code replay accepted.");
                fixture.Client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
                using var status = await fixture.Client.GetAsync("/_wafish/auth/session");
                var body = await status.Content.ReadAsStringAsync();
                using var json = JsonDocument.Parse(body);
                Check(json.RootElement.GetProperty("githubLogin").GetString() == "octocat" &&
                    json.RootElement.GetProperty("provider").GetString() == "github", "Session did not distinguish GitHub login from display name.");
                Check(json.RootElement.GetProperty("authenticated").GetBoolean() && !body.Contains("github-access"), "Session failed or leaked token.");
                using (var denied = await fixture.Client.PostAsync("/_wafish/auth/logout", null))
                    Check(denied.StatusCode == HttpStatusCode.Forbidden, "Logout omitted CSRF validation.");
                using var logout = new HttpRequestMessage(HttpMethod.Post, "/_wafish/auth/logout");
                logout.Headers.Add("Origin", "https://site.test");
                logout.Headers.Add("X-Wafish-CSRF", json.RootElement.GetProperty("csrfToken").GetString());
                using var loggedOut = await fixture.Client.SendAsync(logout);
                Check(loggedOut.StatusCode == HttpStatusCode.NoContent, "GitHub logout failed.");
                using var ended = await fixture.Client.GetAsync("/_wafish/auth/session");
                Check((await ended.Content.ReadAsStringAsync()).Contains("\"authenticated\":false"), "Logged-out session retained.");
                remote.Unavailable = true;
                var unavailable = await Challenge();
                using var failure = await Callback(unavailable.State, unavailable.Cookies, "code=unavailable");
                Check(failure.StatusCode == HttpStatusCode.BadRequest, "Provider failure was accepted.");
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>
    /// Controls HTTP responses used by the git hub handler checks.
    /// </summary>
    internal sealed class GitHubHandler : HttpMessageHandler
    {
        public string Challenge = "";
        internal string Callback = "https://site.test/_wafish/auth/callback/website/github";
        public string User = "{}";
        public bool Unavailable;
        private readonly HashSet<string> _codes = [];

        /// <summary>
        /// Sends git hub handler to its target.
        /// </summary>
        /// <param name="request">The outgoing HTTP request and its headers.</param>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Unavailable)
            {
                return new(HttpStatusCode.ServiceUnavailable);
            }

            if (request.RequestUri!.AbsolutePath == "/login/oauth/access_token")
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
                var verifier = form["code_verifier"].ToString();
                Check(WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) == Challenge, "Wrong PKCE verifier.");
                Check(form["redirect_uri"] == Callback && form["client_secret"] == "test-secret", "Wrong token exchange.");
                if (!_codes.Add(form["code"].ToString()))
                {
                    return new(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"invalid_grant\"}") };
                }

                return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"github-access\",\"refresh_token\":\"github-refresh\",\"token_type\":\"bearer\",\"expires_in\":28800}") };
            }
            Check(request.RequestUri.AbsoluteUri == "https://api.github.com/user" && request.Headers.Authorization?.Parameter == "github-access", "Wrong identity request.");
            return new(HttpStatusCode.OK) { Content = new StringContent(User) };
        }
    }
}

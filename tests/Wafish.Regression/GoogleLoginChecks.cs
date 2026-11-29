using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authentication.OAuth;
using Wafish.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Wafish.Administration.Management;
using Wafish.Plugin.ExternalLogin;
using Wafish.Services;

/// <summary>
/// Verifies google login behavior in the regression runner.
/// </summary>
internal static class GoogleLoginChecks
{
    private const string Authority = "https://accounts.google.com";

    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool condition, string message) => ClaimsTransformChecks.Check(condition, message);

    /// <summary>
    /// Handles provider google login.
    /// </summary>
    internal static ExternalLoginProvider Provider() => new()
    {
        Id = "google",
        DisplayName = "Google",
        Authority = Authority,
        ClientIdReference = "GOOGLE_CLIENT_ID",
        ClientSecretReference = "GOOGLE_CLIENT_SECRET",
        Scopes = ["openid", "profile", "email"]
    };

    /// <summary>
    /// Handles configuration google login.
    /// </summary>
    /// <param name="profile">The profile used for google login.</param>
    /// <param name="redis">The Redis used for google login.</param>
    private static IConfiguration Configuration(ExternalLoginOptions profile, string redis) => new ConfigurationBuilder()
        .AddJsonStream(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { Gateway = new { ExternalLogin = profile } })))
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GOOGLE_CLIENT_ID"] = "test-google-client",
            ["GOOGLE_CLIENT_SECRET"] = "test-google-secret",
            ["GITHUB_CLIENT_ID"] = "test-client",
            ["GITHUB_CLIENT_SECRET"] = "test-secret",
            ["Secrets:Redis"] = redis
        }).Build();

    /// <summary>
    /// Runs the regression scenarios for google login.
    /// </summary>
    /// <param name="run">The run used for google login.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Google login: OIDC configuration, secret references, and linking capability", () =>
        {
            var profile = GitHubLoginChecks.Profile(Path.GetTempPath());
            profile.Sites[0].Providers = [Provider()];
            Check(new ExternalLoginCatalog(profile).Options.Sites.Single().Providers.Single().Type == "Oidc", "Google requires a separate provider adapter.");
            Check(ExternalLoginCatalog.Callback("website", "google") == "/_wafish/auth/callback/website/google", "Google callback changed.");
            Check(VisitorAccountLinking.IsGoogle(Provider()), "Google freshness profile was not selected.");
            Check(VisitorAccountLinking.IsGoogle(new() { Authority = "https://ACCOUNTS.GOOGLE.COM/" }), "Authority normalization bypassed Google freshness checks.");
            Check(!VisitorAccountLinking.IsGoogle(new() { Authority = "https://identity.test" }) && !VisitorAccountLinking.IsGoogle(new() { Type = "GitHub" }), "Existing provider linking changed.");

            foreach (var reference in new[] { "GOOGLE_CLIENT_ID", "GOOGLE_CLIENT_SECRET" })
            {
                var configuration = Configuration(profile, "127.0.0.1:1");
                configuration[reference] = null;

                try
                {
                    new ServiceCollection().AddWafishExternalLogin(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    throw new Exception("Missing Google credential accepted.");
                }
                catch (ArgumentException error)
                {
                    Check(!error.Message.Contains("test-google"), "Credential value leaked in an error.");
                }
            }

            return Task.CompletedTask;
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } redis)
        {
            return;
        }

        foreach (var live in new[] { false, true })
        {
            await run("Google login: " + (live ? "live" : "static") + " discovery, signed callbacks, API access, and verified account linking", () => ProtocolAsync(redis, live));
        }
    }

    /// <summary>
    /// Handles protocol google login.
    /// </summary>
    /// <param name="redis">The Redis used for google login.</param>
    /// <param name="live">The live used for google login.</param>
    private static async Task ProtocolAsync(string redis, bool live)
    {
        var directory = Path.Combine(Path.GetTempPath(), "wafish-google-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var github = new GitHubLoginChecks.GitHubHandler { User = "{\"id\":123,\"login\":\"fixture\"}" };
        using var provider = new GoogleProvider();
        using var signing = RSA.Create(2048);
        using var certificates = ControllerChecks.Certificates.Create();

        try
        {
            var profile = GitHubLoginChecks.Profile(Path.Combine(directory, "keys"));
            profile.EnableLiveProviders = live;
            var site = profile.Sites[0];
            site.EnableAccountLinking = true;
            site.Providers = [Provider(), site.Providers[0]];
            site.ApiTokens = new() { SigningKeyReference = "Signing" };
            site.ApiTargets = [new() { Id = "support", Audience = "support-api", Origins = ["https://support.test"], RequiredScopes = ["support:write"], TokenMode = VisitorApiTokenMode.WafishIssued, ApplicationPolicy = "support-user" }];
            var backendBuilder = WebApplication.CreateBuilder();
            backendBuilder.Logging.ClearProviders();
            backendBuilder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificates.Server)));
            backendBuilder.Services.AddAuthentication("Bearer").AddJwtBearer("Bearer", options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new() { ValidIssuer = "https://site.test/_wafish/auth", ValidAudience = "support-api", IssuerSigningKey = new RsaSecurityKey(signing), ValidAlgorithms = ["RS256"], ValidateIssuerSigningKey = true };
            });
            backendBuilder.Services.AddAuthorization(options => options.AddPolicy("support", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "support:write")));
            await using var backend = backendBuilder.Build();
            backend.UseAuthentication();
            backend.UseAuthorization();
            backend.MapPost("/api", (HttpContext context) =>
            {
                Check(!context.Request.Headers.ContainsKey("Cookie") && !context.Request.Headers.ContainsKey("X-Wafish-CSRF"), "Browser credentials reached the API.");
                return Results.Json(new { account = context.User.FindFirst("sub")!.Value });
            }).RequireAuthorization("support");
            await backend.StartAsync();
            site.ApiTargets[0].Origins = [backend.Urls.Single()];
            var configuration = Configuration(profile, redis);
            configuration["Signing"] = signing.ExportRSAPrivateKeyPem();
            var address = 1;
            await using var fixture = await RedirectChecks.Fixture.Start(directory: directory, trustedForwarding: true,
                beforeGateway: app => app.Use((context, next) =>
{
    context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2." + Interlocked.Increment(ref address));
    return next(context);
}),
                configure: services =>
                {
                    services.AddWafishExternalLogin(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    if (live)
                    {
                        services.AddWafishVisitorProviderAdministration();
                    }

                    services.Configure<OAuthOptions>(ExternalLoginCatalog.OidcScheme("website", "github"), options => options.Backchannel = new HttpClient(github, false));
                    services.Replace(ServiceDescriptor.Singleton<Yarp.ReverseProxy.Forwarder.IForwarderHttpClientFactory>(new VisitorTokenChecks.PinnedForwarder(certificates.Server.Thumbprint)));
                    services.AddAuthorization(options => options.AddPolicy("support-user", policy => policy.RequireAuthenticatedUser()));
                    services.Configure<OpenIdConnectOptions>(ExternalLoginCatalog.OidcScheme("website", "google"), options =>
                    {
                        options.Backchannel = new HttpClient(provider, false);
                        options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(Authority + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever(options.Backchannel));
                        options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
                    });
                });
            fixture.Client.DefaultRequestHeaders.Host = "site.test";
            fixture.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

            async Task<HttpResponseMessage> Get(string path, string? cookie = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                if (cookie != null)
                {
                    request.Headers.Add("Cookie", cookie);
                }

                return await fixture.Client.SendAsync(request);
            }

            async Task<Challenge> ChallengeAsync()
            {
                using var response = await Get("/_wafish/auth/login/google?returnUrl=%2Flogged-in%2F");
                Check(response.StatusCode == HttpStatusCode.Redirect, "Google challenge failed.");
                var target = response.Headers.Location!;
                var query = QueryHelpers.ParseQuery(target.Query);
                Check(target.GetLeftPart(UriPartial.Path) == Authority + "/o/oauth2/v2/auth", "Wrong authorization endpoint.");
                Check(query["client_id"] == "test-google-client" && query["redirect_uri"] == "https://site.test/_wafish/auth/callback/website/google", "Wrong client or callback.");
                Check(query["response_type"] == "code" && query["code_challenge_method"] == "S256" && query["nonce"].ToString().Length > 0, "Code flow, PKCE, or nonce missing.");
                Check(query["scope"].ToString().Split(' ').Order().SequenceEqual(new[] { "email", "openid", "profile" }) && !query.ContainsKey("access_type") && !query.ContainsKey("client_secret"), "Unexpected Google grant or secret disclosure.");
                return new(query["state"]!, string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])), query["nonce"]!, query["code_challenge"]!);
            }
            var lastCode = "";

            async Task<HttpResponseMessage> Callback(Challenge challenge, string failure = "", bool cookies = true)
            {
                var code = lastCode = Guid.NewGuid().ToString("N");
                provider.Codes[code] = (challenge, failure);
                return await Get("/_wafish/auth/callback/website/google?" + (failure == "denied" ? "error=access_denied" : "code=" + code) + "&state=" + Uri.EscapeDataString(challenge.State), cookies ? challenge.Cookies : null);
            }
            using (var selector = await Get("/_wafish/auth/login"))
            {
                var html = await selector.Content.ReadAsStringAsync();
                Check(html.Contains("/login/google") && html.Contains("/login/github"), "Combined provider selection missing.");
            }
            foreach (var failure in new[] { "nonce", "signature", "issuer", "audience", "expired", "subject", "denied", "provider" })
            {
                using (var response = await Callback(await ChallengeAsync(), failure))
                    Check(response.StatusCode == HttpStatusCode.BadRequest && !HasSession(response), "Invalid Google callback created a session: " + failure);
            }

            var badState = await ChallengeAsync();
            using (var response = await Callback(badState with { State = "invalid" }))
                Check(response.StatusCode == HttpStatusCode.BadRequest, "Invalid state accepted.");
            using (var response = await Callback(await ChallengeAsync(), cookies: false))
                Check(response.StatusCode == HttpStatusCode.BadRequest, "Missing correlation accepted.");
            var forgedLink = await ChallengeAsync();
            var oidc = fixture.App.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(ExternalLoginCatalog.OidcScheme("website", "google"));
            var linkProperties = oidc.StateDataFormat.Unprotect(forgedLink.State)!;
            linkProperties.Items[VisitorAccountLinking.LinkKey] = new string('A', 64);
            using (var rejected = await Callback(forgedLink with { State = oidc.StateDataFormat.Protect(linkProperties) }))
                Check(rejected.StatusCode == HttpStatusCode.BadRequest && !HasSession(rejected), "Google linking callback bypassed intent validation.");
            using (var single = await Callback(await ChallengeAsync()))
            {
                var singleCookie = single.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor")).Split(';')[0];
                using var status = await Get("/_wafish/auth/session", singleCookie);
                using var json = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
                using var request = new HttpRequestMessage(HttpMethod.Post, "/_wafish/auth/logout");
                request.Headers.Add("Cookie", singleCookie);
                request.Headers.Add("Origin", "https://site.test");
                request.Headers.Add(ExternalLoginRuntime.CsrfHeader, json.RootElement.GetProperty("csrfToken").GetString());
                using var logout = await fixture.Client.SendAsync(request);
                Check(logout.StatusCode == HttpStatusCode.NoContent && logout.Headers.Location == null, "Google single-session logout failed.");
            }
            var valid = await ChallengeAsync();
            using var completed = await Callback(valid);
            Check(completed.StatusCode == HttpStatusCode.Redirect && completed.Headers.Location!.OriginalString == "/logged-in/", "Verified Google login failed.");
            using (var replay = await Get("/_wafish/auth/callback/website/google?code=" + lastCode + "&state=" + Uri.EscapeDataString(valid.State), valid.Cookies))
                Check(replay.StatusCode == HttpStatusCode.BadRequest, "Google callback replay accepted.");
            var cookie = completed.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor")).Split(';')[0];
            var cookieOptions = fixture.App.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ExternalLoginCatalog.CookieScheme("website"));
            var handle = cookieOptions.TicketDataFormat.Unprotect(cookie.Split('=', 2)[1])!;
            var session = (await cookieOptions.SessionStore!.RetrieveAsync(handle.Principal.FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")!.Value))!;
            Check(session.Principal.FindFirst("sub")!.Value == "google-subject" && session.Principal.FindFirst("name") == null && session.Properties.GetTokenValue("refresh_token") == null, "Optional Google claims or absent refresh token broke login.");
            Check(!session.Properties.Items.ContainsKey(VisitorSessionIdentity.ProviderSessionKey), "Absent OIDC session ID became an invalid stored value.");
            var account = session.Properties.Items[VisitorAccounts.AccountKey]!;
            using (var status = await Get("/_wafish/auth/session", cookie))
            {
                var text = await status.Content.ReadAsStringAsync();
                Check(text.Contains("\"authenticated\":true") && !text.Contains("google-access"), "Session response exposed credentials.");
            }
            var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
            Check((await routes.TryAddClusterConfig(new() { ClusterId = "support", Destinations = new Dictionary<string, Yarp.ReverseProxy.Configuration.DestinationConfig> { ["one"] = new() { Address = backend.Urls.Single() } } })).Success, "API cluster failed.");

            foreach (var (id, path) in new[] { ("api", "/api"), ("private", "/logged-in/{**rest}"), ("public", "/public") })
            {
                Check((await routes.TryAddRouteConfig(new() { RouteId = id, ClusterId = id == "api" ? "support" : null, Match = new() { Hosts = ["site.test"], Path = path } })).Success, "Google route setup failed.");
                if (id != "api")
                {
                    await fixture.Bind(id, "redirect", "{\"target\":\"/allowed\"}");
                }

                if (id != "public")
                {
                    await fixture.Bind(id, "external-login", id == "api" ? "{\"site\":\"website\",\"mode\":\"api\",\"apiTarget\":\"support\"}" : "{\"site\":\"website\",\"mode\":\"page\"}");
                }

                await fixture.WaitRoute(id);
            }

            using (var page = await Get("/logged-in/", cookie))
                Check((int)page.StatusCode == 307, "Google session did not unlock protected pages.");
            using (var page = await Get("/public"))
                Check((int)page.StatusCode == 307, "Public page required login.");

            async Task<HttpResponseMessage> Post(string path, bool csrf = true, string? currentCookie = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path);
                request.Headers.Add("Cookie", currentCookie ?? cookie);
                if (csrf)
                {
                    request.Headers.Add("Origin", "https://site.test");
                    request.Headers.Add(ExternalLoginRuntime.CsrfHeader, session.Properties.Items[".wafish-csrf"]!);
                }

                return await fixture.Client.SendAsync(request);
            }
            using (var denied = await Post("/api", false))
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "Google session bypassed API CSRF.");
            // The fixture issues an expired provider access token. Application tokens must still work without refresh.
            using (var api = await Post("/api"))
                Check(api.IsSuccessStatusCode && (await api.Content.ReadAsStringAsync()).Contains(account), "Application API required a Google API grant or refresh token.");
            using (var page = await Get(VisitorAccountLinking.Page, cookie))
            {
                var html = await page.Content.ReadAsStringAsync();
                Check(html.Contains("Link github") && html.Contains("<form"), "Fresh Google authentication did not allow account changes.");
            }
            using (var denied = await Post(VisitorAccountLinking.Page + "/link"))
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "Google session initiated linking.");
            using (var denied = await Post(VisitorAccountLinking.Page + "/unlink"))
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "Google session initiated unlinking.");
            if (live)
            {
                var admin = fixture.App.Services.GetRequiredService<VisitorProviderAdministration>();
                var draft = await admin.ImportAsync("local", 0, "test");
                await admin.ValidateAsync("local", new(draft.Revision, draft.Draft));
            }

            var linking = new DefaultHttpContext { RequestServices = fixture.App.Services };
            linking.Request.Scheme = "https";
            linking.Request.Host = new("site.test");
            var properties = new AuthenticationProperties { RedirectUri = VisitorAccountLinking.Page };
            properties.Items[VisitorAccountLinking.LinkKey] = new string('A', 64);
            if (live)
            {
                await fixture.App.Services.GetRequiredService<VisitorProviderManager>().ChallengeAsync(linking, "website", "google", properties);
            }
            else
            {
                await using var scope = fixture.App.Services.CreateAsyncScope();
                linking.RequestServices = scope.ServiceProvider;
                await linking.ChallengeAsync(ExternalLoginCatalog.OidcScheme("website", "google"), properties);
            }
            Check(linking.Response.StatusCode == 302, "Google linking challenge failed.");
            var linkQuery = QueryHelpers.ParseQuery(new Uri(linking.Response.Headers.Location!).Query);
            Check(linkQuery["prompt"] == "select_account" && !linkQuery.ContainsKey("max_age") && linkQuery["claims"].ToString().Contains("auth_time"), "Google received unsupported freshness parameters.");
            using (var logout = await Post("/_wafish/auth/logout/all"))
                Check(logout.StatusCode == HttpStatusCode.NoContent, "Google local logout failed: " + logout.StatusCode);
            using (var denied = await Post("/api"))
                Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Logged-out Google session reached API.");
            await LinkingChecks();
            Check(provider.MetadataRequests > 0 && provider.KeyRequests > 0, "OIDC discovery or signing key retrieval was bypassed.");

            async Task<AuthenticationTicket> Ticket(string value)
            {
                var encoded = cookieOptions.TicketDataFormat.Unprotect(value.Split('=', 2)[1])!;
                return (await cookieOptions.SessionStore!.RetrieveAsync(encoded.Principal.FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")!.Value))!;
            }

            async Task LinkingChecks()
            {
                using var start = await Get("/_wafish/auth/login/github");
                var query = QueryHelpers.ParseQuery(start.Headers.Location!.Query);
                github.Challenge = query["code_challenge"]!;
                var correlations = string.Join("; ", start.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));
                using var signedIn = await Get("/_wafish/auth/callback/website/github?code=test-code&state=" + Uri.EscapeDataString(query["state"]!), correlations);
                Check(signedIn.StatusCode == HttpStatusCode.Redirect, "GitHub linking initiator login failed.");
                var originalCookie = signedIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor")).Split(';')[0];
                var original = await Ticket(originalCookie);
                var originalAccount = original.Properties.Items[VisitorAccounts.AccountKey]!;

                async Task<Challenge> Begin()
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, VisitorAccountLinking.Page + "/link")
                    { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["provider"] = "google", ["consent"] = "yes", ["revision"] = "1", ["csrfToken"] = original.Properties.Items[".wafish-csrf"]! }) };
                    request.Headers.Add("Cookie", originalCookie);
                    request.Headers.Add("Origin", "https://site.test");
                    using var response = await fixture.Client.SendAsync(request);
                    Check(response.StatusCode == HttpStatusCode.Redirect, "Google target linking failed.");
                    var q = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
                    return new(q["state"]!, string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])) + "; " + originalCookie, q["nonce"]!, q["code_challenge"]!);
                }
                provider.Subject = "google-link-subject";

                foreach (var failure in new[] { "auth-missing", "auth-stale", "auth-future", "auth-malformed", "auth-duplicate" })
                {
                    using var rejected = await Callback(await Begin(), failure);
                    Check(rejected.StatusCode == HttpStatusCode.Forbidden && !HasSession(rejected), "Invalid Google authentication freshness accepted: " + failure);
                    var explanation = await rejected.Content.ReadAsStringAsync();
                    Check(explanation.Contains(failure == "auth-stale" ? "Google authentication is too old." : "Google did not provide valid authentication-time proof."), "Google linking rejection misidentified missing or old proof.");
                    Check(explanation.Contains("Return to your account") && rejected.Headers.CacheControl?.NoStore == true, "Google linking rejection lost recovery or cache protection.");
                }

                using (var cancelled = await Callback(await Begin(), "denied"))
                    Check(cancelled.StatusCode == HttpStatusCode.BadRequest, "Cancelled linking succeeded.");
                var approved = await Begin();
                using (var linked = await Callback(approved))
                    Check(linked.StatusCode == HttpStatusCode.SeeOther, "Verified Google ownership was not linked.");
                using (var replay = await Get("/_wafish/auth/callback/website/google?code=" + lastCode + "&state=" + Uri.EscapeDataString(approved.State), approved.Cookies))
                    Check(replay.StatusCode == HttpStatusCode.BadRequest, "Google link callback replay succeeded.");
                using (var old = await Get("/_wafish/auth/session", originalCookie))
                    Check((await old.Content.ReadAsStringAsync()).Contains("\"authenticated\":false"), "Linking preserved the original session.");
                using var relogin = await Callback(await ChallengeAsync());
                var linkedCookie = relogin.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor")).Split(';')[0];
                var linkedTicket = await Ticket(linkedCookie);
                Check(linkedTicket.Properties.Items[VisitorAccounts.AccountKey] == originalAccount, "Google login changed the linked account ID.");
                var accounts = fixture.App.Services.GetRequiredService<IVisitorAccountLinkRepository>();
                var snapshot = (await accounts.ReadAsync(site.Origin, originalAccount))!;
                Check(snapshot.Identities.Length == 2 && snapshot.Account.Revision == 2, "Google link was not persisted exactly once.");
                using var staleLogin = await Callback(await ChallengeAsync(), "auth-stale");
                var staleCookie = staleLogin.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor")).Split(';')[0];
                using var stalePage = await Get(VisitorAccountLinking.Page, staleCookie);
                Check((await stalePage.Content.ReadAsStringAsync()).Contains("Sign in again before changing"), "Old Google SSO authentication allowed account changes.");
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// Checks for the presence of session.
    /// </summary>
    /// <param name="response">The HTTP response returned by the remote server.</param>
    private static bool HasSession(HttpResponseMessage response) => response.Headers.TryGetValues("Set-Cookie", out var values) && values.Any(v => v.StartsWith("__Host-wafish-visitor"));

    /// <summary>
    /// Holds the data needed to complete an operation in the google login checks.
    /// </summary>
    /// <param name="State">The state included in this challenge.</param>
    /// <param name="Cookies">The cookies included in this challenge.</param>
    /// <param name="Nonce">The nonce included in this challenge.</param>
    /// <param name="Pkce">The pkce included in this challenge.</param>
    private sealed record Challenge(string State, string Cookies, string Nonce, string Pkce);

    /// <summary>
    /// Supplies google data to callers.
    /// </summary>
    private sealed class GoogleProvider : HttpMessageHandler
    {
        private readonly RSA _key = RSA.Create(2048);
        internal readonly Dictionary<string, (Challenge Challenge, string Failure)> Codes = [];
        internal int MetadataRequests, KeyRequests;
        internal string Subject = "google-subject";

        /// <summary>
        /// Sends google provider to its target.
        /// </summary>
        /// <param name="request">The outgoing HTTP request and its headers.</param>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == Authority + "/.well-known/openid-configuration")
            {
                MetadataRequests++;
                return Json(new { issuer = Authority, authorization_endpoint = Authority + "/o/oauth2/v2/auth", token_endpoint = "https://oauth2.googleapis.com/token", jwks_uri = "https://www.googleapis.com/oauth2/v3/certs", response_types_supported = new[] { "code" }, subject_types_supported = new[] { "public" }, id_token_signing_alg_values_supported = new[] { "RS256" }, code_challenge_methods_supported = new[] { "S256" } });
            }
            if (uri == "https://www.googleapis.com/oauth2/v3/certs")
            {
                KeyRequests++;
                var key = _key.ExportParameters(false);
                return Json(new { keys = new[] { new { kty = "RSA", kid = "fixture", use = "sig", alg = "RS256", n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!) } } });
            }
            Check(uri == "https://oauth2.googleapis.com/token", "Unexpected provider network request.");
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            Check(form["grant_type"] == "authorization_code" && form["client_id"] == "test-google-client" && form["client_secret"] == "test-google-secret", "Unexpected Google token request.");
            Check(form["redirect_uri"] == "https://site.test/_wafish/auth/callback/website/google", "Token exchange changed callback.");
            if (!Codes.Remove(form["code"]!, out var entry))
            {
                return new(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"invalid_grant\"}") };
            }

            Check(Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))) == entry.Challenge.Pkce, "PKCE verifier did not match challenge.");
            if (entry.Failure == "provider")
            {
                return new(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"invalid_grant\"}") };
            }

            var claims = new List<Claim> { new("nonce", entry.Failure == "nonce" ? "wrong" : entry.Challenge.Nonce), new("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64) };
            if (entry.Failure != "subject")
            {
                claims.Add(new("sub", Subject));
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (entry.Failure != "auth-missing")
            {
                claims.Add(new("auth_time", entry.Failure switch { "auth-stale" => (now - 600).ToString(), "auth-future" => (now + 600).ToString(), "auth-malformed" => "invalid", _ => now.ToString() }, entry.Failure == "auth-malformed" ? ClaimValueTypes.String : ClaimValueTypes.Integer64));
            }

            if (entry.Failure == "auth-duplicate")
            {
                claims.Add(new("auth_time", (now - 1).ToString(), ClaimValueTypes.Integer64));
            }

            using var other = RSA.Create(2048);
            var jwt = new JwtSecurityToken(entry.Failure == "issuer" ? "https://wrong.test" : Authority, entry.Failure == "audience" ? "other-client" : "test-google-client", claims,
                DateTime.UtcNow.AddHours(-1), entry.Failure == "expired" ? DateTime.UtcNow.AddMinutes(-10) : DateTime.UtcNow.AddMinutes(5), new(new RsaSecurityKey(entry.Failure == "signature" ? other : _key) { KeyId = "fixture" }, SecurityAlgorithms.RsaSha256));
            return Json(new { id_token = new JwtSecurityTokenHandler().WriteToken(jwt), access_token = "google-access-private", token_type = "Bearer", expires_in = -1, scope = "openid profile email" });
        }

        /// <summary>
        /// Handles JSON google provider.
        /// </summary>
        /// <param name="value">The value used for google provider.</param>
        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

        /// <summary>
        /// Releases resources held by google provider according to the disposal mode.
        /// </summary>
        /// <param name="disposing">Whether to release managed resources as part of disposal.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _key.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

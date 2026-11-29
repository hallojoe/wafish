using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Wafish.Administration.Management;
using Wafish.Plugin.ExternalLogin;
using Wafish.Runtime.Management;
using Wafish.Services;
using Wafish.Storage;

/// <summary>
/// Verifies visitor token behavior in the regression runner.
/// </summary>
internal static class VisitorTokenChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool condition, string message) => ClaimsTransformChecks.Check(condition, message);

    /// <summary>
    /// Checks that reject.
    /// </summary>
    /// <param name="action">The action used for visitor token.</param>
    private static async Task Reject<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
            throw new Exception("Expected " + typeof(T).Name);
        }
        catch (T)
        {
        }
    }

    /// <summary>
    /// Handles profile visitor token.
    /// </summary>
    /// <param name="directory">The directory used for visitor token.</param>
    private static ExternalLoginOptions Profile(string directory)
    {
        var profile = GitHubLoginChecks.Profile(directory);
        profile.Sites[0].ApiTokens = new() { SigningKeyReference = "Signing" };
        profile.Sites[0].ApiTargets = [new() { Id = "support", Audience = "support-api", Origins = ["https://support.test"], RequiredScopes = ["support:write"], TokenMode = VisitorApiTokenMode.WafishIssued, ApplicationPolicy = "support-user" }];
        return profile;
    }

    /// <summary>
    /// Runs the regression scenarios for visitor token.
    /// </summary>
    /// <param name="run">The run used for visitor token.</param>
    public static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Visitor tokens: durable website identities, concurrent resolution, and controller authorization", async () =>
        {
            using var certificates = ControllerChecks.Certificates.Create();
            await using var controller = await ControllerChecks.Fixture.Controller(certificates);
            var repository = controller.App.Services.GetRequiredService<IVisitorAccountRepository>();
            var identity = new VisitorIdentity("https://site.test", "github", "https://github.com", "42");
            var accounts = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => repository.ResolveAsync(identity)));
            Check(accounts.Select(a => a.Id).Distinct().Count() == 1 && accounts[0].Id != "42", "Concurrent identity resolution created distinct accounts.");
            Check((await repository.ResolveAsync(identity with { Site = "https://other.test" })).Id != accounts[0].Id, "Account crossed websites.");
            Check((await repository.ResolveAsync(identity with { Provider = "other" })).Id != accounts[0].Id, "Provider identity collapsed.");
            await Reject<ArgumentException>(() => repository.ResolveAsync(identity with { Issuer = "http://issuer.test" }));
            var service = controller.App.Services.GetRequiredService<ControllerService>();
            var state = await service.EnrollAsync(new(0, "one", "production", [certificates.Client.GetCertHashString(HashAlgorithmName.SHA256)], false), "operator");
            state = await service.PublishAsync(new(state.Revision, "production", new(1, 1, [], [], []) { VisitorSites = [identity.Site] }, ["one"]), "operator");
            var options = new ManagedGatewayOptions
            {
                Controller = controller.Address,
                GatewayId = "one",
                Group = "production",
                StateDirectory = Path.GetTempPath(),
                ClientCertificate = () => X509CertificateLoader.LoadPkcs12(certificates.Client.Export(X509ContentType.Pfx), null),
                ControllerTrustRoots = [certificates.Root],
                RevocationMode = X509RevocationMode.NoCheck
            };
            var remote = new ManagedVisitorAccountRepository(options);
            Check((await remote.ResolveAsync(identity)).Id == accounts[0].Id, "Controller identity resolution changed the account.");
            await Reject<HttpRequestException>(() => remote.ResolveAsync(identity with { Site = "https://other.test" }));
            state = await service.EnrollAsync(new(state.Revision, "one", "production", [certificates.Client.GetCertHashString(HashAlgorithmName.SHA256)], true), "operator");
            await Reject<HttpRequestException>(() => remote.ResolveAsync(identity));
            await controller.App.StopAsync();
            await Reject<HttpRequestException>(() => remote.ResolveAsync(identity));
        });
        await run("Visitor tokens: RS256 trust, bounded lifetime, scope policy, rotation, and public-only JWKS", async () =>
        {
            using var first = RSA.Create(2048);
            using var second = RSA.Create(2048);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Signing"] = first.ExportRSAPrivateKeyPem(), ["Previous"] = first.ExportRSAPublicKeyPem() }).Build();
            var clock = new Clock();
            var issuer = new VisitorApiTokenIssuer(configuration, clock);
            var catalog = new ExternalLoginCatalog(Profile(Path.GetTempPath()));
            var site = catalog.Site("website");
            var target = site.ApiTargets.Single();
            var account = Guid.NewGuid().ToString("N");
            var token = issuer.Issue(site, target, account);
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
            Check(jwt.Subject == account && jwt.Issuer == VisitorApiTokenIssuer.Issuer(site) && jwt.Audiences.Single() == "support-api", "Application identity or trust mismatch.");
            Check((jwt.ValidTo - jwt.IssuedAt).TotalSeconds == 300 && jwt.Claims.Single(c => c.Type == "scope").Value == "support:write", "Lifetime or application scopes changed.");
            var secondToken = issuer.Issue(site, target, account);
            Check(new JwtSecurityTokenHandler().ReadJwtToken(secondToken).Id != jwt.Id, "Token identifiers were reused.");
            Validate(token, issuer.Jwks(site), site, clock);
            configuration["Signing"] = second.ExportRSAPrivateKeyPem();
            var rotated = issuer.Issue(site, target, account);
            var jwks = issuer.Jwks(site);
            Validate(token, jwks, site, clock);
            Validate(rotated, jwks, site, clock);
            Check(new JwtSecurityTokenHandler().ReadJwtToken(rotated).Header.Kid != jwt.Header.Kid, "Rotation reused the key ID.");
            var publicJson = JsonSerializer.Serialize(jwks);
            Check(!publicJson.Contains("PRIVATE") && !publicJson.Contains("\"d\"") && !publicJson.Contains("\"p\""), "JWKS exposed private material.");
            await Reject<SecurityTokenException>(() =>
{
    Validate(token, jwks, site, clock, "wrong");
    return Task.CompletedTask;
});
            await Reject<SecurityTokenException>(() =>
{
    Validate(token[..^5] + "xxxxx", jwks, site, clock);
    return Task.CompletedTask;
});
            clock.Advance(TimeSpan.FromMinutes(7));
            await Reject<SecurityTokenException>(() =>
{
    Validate(token, jwks, site, clock);
    return Task.CompletedTask;
});
            Check(JsonDocument.Parse(JsonSerializer.Serialize(issuer.Jwks(site))).RootElement.GetProperty("keys").GetArrayLength() == 1, "Expired rotation key was retained indefinitely.");
            site.ApiTokens!.VerificationKeyReferences = ["Previous"];
            Check(JsonDocument.Parse(JsonSerializer.Serialize(new VisitorApiTokenIssuer(configuration, clock).Jwks(site))).RootElement.GetProperty("keys").GetArrayLength() == 2, "Restart omitted configured previous keys.");
            var profile = Profile(Path.GetTempPath());
            var stamp = new ExternalLoginCatalog(profile).Stamp("website");
            profile.Sites[0].ApiTokens!.VerificationKeyReferences = ["Previous"];
            Check(new ExternalLoginCatalog(profile).Stamp("website") == stamp, "Key references invalidated visitor sessions.");
            profile.Sites[0].ApiTargets[0].ApplicationPolicy = null;
            await Reject<ArgumentException>(() =>
{
    _ = new ExternalLoginCatalog(profile);
    return Task.CompletedTask;
});
            await Reject<InvalidOperationException>(() =>
{
    issuer.Issue(site, target, "provider-id");
    return Task.CompletedTask;
});
            configuration["Signing"] = "invalid";
            await Reject<InvalidOperationException>(() =>
{
    issuer.Issue(site, target, account);
    return Task.CompletedTask;
});
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } redis)
        {
            return;
        }

        await run("Visitor tokens: GitHub account login, API policy, private sessions, logout, and account-service outages", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-api-token-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                using var key = RSA.Create(2048);
                var profile = Profile(directory);
                var configuration = GitHubLoginChecks.Configuration(profile, redis);
                configuration["Signing"] = key.ExportRSAPrivateKeyPem();
                var provider = new GitHubLoginChecks.GitHubHandler { User = "{\"id\":42,\"login\":\"visitor\"}" };
                var accountService = new AccountService();
                using var certificates = ControllerChecks.Certificates.Create();
                var apiBuilder = WebApplication.CreateBuilder();
                apiBuilder.Logging.ClearProviders();
                apiBuilder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificates.Server)));
                apiBuilder.Services.AddAuthentication("Bearer").AddJwtBearer("Bearer", options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new()
                    {
                        ValidIssuer = "https://site.test/_wafish/auth",
                        ValidAudience = "support-api",
                        IssuerSigningKey = new RsaSecurityKey(key),
                        ValidAlgorithms = ["RS256"],
                        ValidateIssuerSigningKey = true,
                        ClockSkew = TimeSpan.FromSeconds(30)
                    };
                });
                apiBuilder.Services.AddAuthorization(options => options.AddPolicy("support", policy => policy.RequireAuthenticatedUser().RequireAssertion(c => c.User.FindFirst("scope")?.Value == "support:write")));
                await using var backend = apiBuilder.Build();
                backend.UseAuthentication();
                backend.UseAuthorization();
                backend.MapGet("/api", (HttpContext context) =>
                {
                    Check(!context.Request.Headers.ContainsKey("Cookie") && !context.Request.Headers.ContainsKey("X-Wafish-CSRF"), "Browser credentials reached API.");
                    return Results.Json(new { submittedBy = context.User.FindFirst("sub")?.Value });
                }).RequireAuthorization("support");
                await backend.StartAsync();
                profile.Sites[0].ApiTargets[0].Origins = [backend.Urls.Single()];
                configuration = GitHubLoginChecks.Configuration(profile, redis);
                configuration["Signing"] = key.ExportRSAPrivateKeyPem();
                await using var fixture = await RedirectChecks.Fixture.Start(trustedForwarding: true, configure: services =>
                {
                    services.AddWafishExternalLogin(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    services.Replace(ServiceDescriptor.Singleton<IVisitorAccountRepository>(accountService));
                    services.Replace(ServiceDescriptor.Singleton<Yarp.ReverseProxy.Forwarder.IForwarderHttpClientFactory>(new PinnedForwarder(certificates.Server.Thumbprint)));
                    services.Configure<OAuthOptions>(ExternalLoginCatalog.OidcScheme("website", "github"), options => options.Backchannel = new HttpClient(provider));
                    services.AddAuthorization(options => options.AddPolicy("support-user", policy => policy.RequireAuthenticatedUser()));
                });
                fixture.Client.DefaultRequestHeaders.Host = "site.test";
                fixture.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

                async Task<HttpResponseMessage> Login()
                {
                    using var challenge = await fixture.Client.GetAsync("/_wafish/auth/login/github?returnUrl=%2Flogged-in%2F");
                    var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
                    provider.Challenge = query["code_challenge"]!;
                    using var request = new HttpRequestMessage(HttpMethod.Get, ExternalLoginCatalog.Callback("website", "github") + "?code=" + Guid.NewGuid().ToString("N") + "&state=" + Uri.EscapeDataString(query["state"]!));
                    request.Headers.Add("Cookie", string.Join("; ", challenge.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
                    return await fixture.Client.SendAsync(request);
                }
                using var login = await Login();
                Check(login.StatusCode == HttpStatusCode.Redirect, "GitHub account login failed: " + login.StatusCode + " " + await login.Content.ReadAsStringAsync());
                var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor"));
                var cookieOptions = fixture.App.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ExternalLoginCatalog.CookieScheme("website"));
                var handle = cookieOptions.TicketDataFormat.Unprotect(cookie.Split(';')[0].Split('=', 2)[1])!;
                var session = (await cookieOptions.SessionStore!.RetrieveAsync(handle.Principal.FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")!.Value))!;
                Check(session.Properties.Items[VisitorAccounts.AccountKey] == accountService.Account && !session.Properties.GetTokens().Any(), "Durable account or GitHub token privacy failed.");
                fixture.Client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
                var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
                Check((await routes.TryAddClusterConfig(new() { ClusterId = "support", Destinations = new Dictionary<string, Yarp.ReverseProxy.Configuration.DestinationConfig> { ["api"] = new() { Address = backend.Urls.Single() } } })).Success, "API cluster setup failed.");
                Check((await routes.TryAddRouteConfig(new() { RouteId = "api", ClusterId = "support", Match = new() { Hosts = ["site.test"], Path = "/api" } })).Success, "API route setup failed.");
                await fixture.Bind("api", "external-login", "{\"site\":\"website\",\"mode\":\"api\",\"apiTarget\":\"support\"}");
                await fixture.WaitRoute("api");
                accountService.Unavailable = true;
                using (var api = await fixture.Client.GetAsync("/api"))
                    Check(api.IsSuccessStatusCode && (await api.Content.ReadAsStringAsync()).Contains(accountService.Account), "Application JWT was not accepted by the API during account-service outage.");
                using (var direct = certificates.Http(new Uri(backend.Urls.Single())))
                {
                    using var anonymous = await direct.GetAsync("/api");
                    Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "API accepted an anonymous caller.");
                    direct.DefaultRequestHeaders.Authorization = new("Bearer", "github-access");
                    using var providerToken = await direct.GetAsync("/api");
                    Check(providerToken.StatusCode == HttpStatusCode.Unauthorized, "API accepted a GitHub token.");
                }
                using (var status = await fixture.Client.GetAsync("/_wafish/auth/session"))
                {
                    var body = await status.Content.ReadAsStringAsync();
                    Check(!body.Contains(accountService.Account) && !body.Contains("access_token"), "Session endpoint exported account or token material.");
                }
                using (var jwks = await fixture.Client.GetAsync("/_wafish/auth/jwks"))
                    Check(jwks.IsSuccessStatusCode && !(await jwks.Content.ReadAsStringAsync()).Contains("PRIVATE"), "Public JWKS failed.");
                using (var metadata = await fixture.Client.GetAsync("/_wafish/auth/token-metadata"))
                    Check((await metadata.Content.ReadAsStringAsync()).Contains("jwks_uri"), "JWT metadata missing.");
                using (var unavailable = await Login())
                {
                    Check(unavailable.StatusCode == HttpStatusCode.ServiceUnavailable, "Account failure was not reported.");
                    Check(!unavailable.Headers.TryGetValues("Set-Cookie", out var cookies) || !cookies.Any(c => c.StartsWith("__Host-wafish-visitor")), "Failed account resolution signed in a visitor.");
                }
                var authorization = fixture.App.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Authorization.AuthorizationOptions>>().Value;
                authorization.AddPolicy("support-user", policy => policy.RequireClaim("denied"));
                using (var denied = await fixture.Client.GetAsync("/api"))
                    Check(denied.StatusCode == HttpStatusCode.Forbidden, "Application policy was bypassed.");
                authorization.AddPolicy("support-user", policy => policy.RequireAuthenticatedUser());
                using var logout = new HttpRequestMessage(HttpMethod.Post, "/_wafish/auth/logout");
                logout.Headers.Add("Origin", "https://site.test");
                logout.Headers.Add("X-Wafish-CSRF", session.Properties.Items[".wafish-csrf"]);
                using (var response = await fixture.Client.SendAsync(logout))
                    Check(response.StatusCode == HttpStatusCode.NoContent, "Logout failed.");
                using (var denied = await fixture.Client.GetAsync("/api"))
                    Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Logout allowed new API issuance.");
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>
    /// Checks the supplied token before it is used by visitor token.
    /// </summary>
    /// <param name="token">The token to check before use.</param>
    /// <param name="jwks">The jwks to check before use.</param>
    /// <param name="site">The site to check before use.</param>
    /// <param name="clock">The clock to check before use.</param>
    /// <param name="audience">The audience to check before use.</param>
    private static void Validate(string token, object jwks, ExternalLoginSite site, Clock clock, string audience = "support-api")
        => new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, new TokenValidationParameters
        {
            ValidIssuer = VisitorApiTokenIssuer.Issuer(site),
            ValidAudience = audience,
            ValidAlgorithms = ["RS256"],
            RequireSignedTokens = true,
            IssuerSigningKeys = new JsonWebKeySet(JsonSerializer.Serialize(jwks)).GetSigningKeys(),
            ValidateIssuerSigningKey = true,
            LifetimeValidator = (before, expiry, _, _) => before <= clock.GetUtcNow().UtcDateTime && expiry > clock.GetUtcNow().UtcDateTime
        }, out _);

    /// <summary>
    /// Provides a controlled clock for clock checks.
    /// </summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        /// <summary>
        /// Returns UTC now for the current operation.
        /// </summary>
        public override DateTimeOffset GetUtcNow() => _now;
        /// <summary>
        /// Moves the clock clock forward by the supplied interval.
        /// </summary>
        /// <param name="duration">The duration used for clock.</param>
        public void Advance(TimeSpan duration) => _now += duration;
    }

    /// <summary>
    /// Coordinates pinned forwarder operations for the test host.
    /// </summary>
    /// <param name="thumbprint">The thumbprint included in this pinned forwarder.</param>
    internal sealed class PinnedForwarder(string thumbprint) : Yarp.ReverseProxy.Forwarder.IForwarderHttpClientFactory
    {
        /// <inheritdoc/>
        public HttpMessageInvoker CreateClient(Yarp.ReverseProxy.Forwarder.ForwarderHttpClientContext context)
            => new(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                SslOptions = new()
                { RemoteCertificateValidationCallback = (_, certificate, _, errors) => certificate?.GetCertHashString() == thumbprint && (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) == 0 }
            });
    }

    /// <summary>
    /// Coordinates account service operations for the test host.
    /// </summary>
    private sealed class AccountService : IVisitorAccountRepository
    {
        public string Account { get; } = Guid.NewGuid().ToString("N"); public bool Unavailable { get; set; }

        /// <inheritdoc/>
        public Task<VisitorAccount> ResolveAsync(VisitorIdentity identity, CancellationToken cancellationToken = default)
            => Unavailable ? throw new HttpRequestException("Unavailable") : Task.FromResult(new VisitorAccount(Account, identity.Site, 1));
    }
}

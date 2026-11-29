using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wafish.Administration.Management;
using Wafish.Plugin.ExternalLogin;
using Wafish.Runtime.Management;
using Wafish.Storage;
using Wafish.ReactUi;

/// <summary>
/// Verifies visitor provider behavior in the regression runner.
/// </summary>
internal static class VisitorProviderChecks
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
    /// <param name="action">The action used for visitor provider.</param>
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
    /// Handles sites visitor provider.
    /// </summary>
    private static VisitorProviderSite[] Sites() => [new("website", "https://site.test", GitHubLoginChecks.Profile(Path.GetTempPath()).Sites[0].Providers)];

    /// <summary>
    /// Runs the regression scenarios for visitor provider.
    /// </summary>
    /// <param name="run">The run used for visitor provider.</param>
    public static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Visitor providers: controller drafts, CAS, explicit import, rollout, and storage bounds", async () =>
        {
            using var certificates = ControllerChecks.Certificates.Create();
            await using var controller = await ControllerChecks.Fixture.Controller(certificates,
                services => services.AddWafishVisitorProviderAdministration(new() { StartupProfiles = new() { ["production"] = Sites() } }).AddWafishReactUi(),
                map: app => app.MapWafishReactUi());
            using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificates.Trusted(certificate!) });
            var shell = await http.GetStringAsync(new Uri(controller.Address, "/console"));
            http.DefaultRequestHeaders.Add("X-Api-Key", ControllerChecks.Fixture.Key);
            var features = await http.GetStringAsync(new Uri(controller.Address, "/ops/api/console/v1/capabilities"));
            Check(!shell.Contains("\"visitorProviders\"") && features.Contains("\"visitorProviders\":true") && features.Contains("\"controller\":true") &&
                controller.App.Services.GetService<Wafish.Services.WafishProxyConfigProvider>() == null,
                "Controller console lost feature flags or registered proxy services.");
            var service = controller.App.Services.GetRequiredService<VisitorProviderAdministration>();
            var repo = controller.App.Services.GetRequiredService<IVisitorProviderRepository>();
            Check((await service.ReadAsync("production")).Revision == 0, "Profiles imported without consent.");
            var draft = await service.ImportAsync("production", 0, "operator");
            await Reject<ControllerConflictException>(() => service.ImportAsync("production", 0, "operator"));
            await Reject<ArgumentException>(() => service.ImportAsync("missing", 0, "operator"));
            await Reject<ArgumentException>(() => service.SaveDraftAsync("production", new(draft.Revision, [new("other", "https://other.test", [])]), "operator"));
            await Reject<ControllerConflictException>(() => service.ValidateAsync("production", new(0, Sites())));
            await service.ValidateAsync("production", new(draft.Revision, Sites()));
            var fleet = controller.App.Services.GetRequiredService<ControllerService>();
            var state = await fleet.PublishAsync(new(0, "production", new(1, 1, [], [], []), []), "operator");
            await Reject<ControllerConflictException>(() => service.ActivateAsync("production", new(draft.Revision, 0), "operator"));
            await service.ActivateAsync("production", new(draft.Revision, state.Revision), "operator");
            var active = await service.ReadAsync("production");
            state = await fleet.ReadAsync();
            Check(state.Groups.Single().Revisions.Last().Configuration.VisitorProviders?.DesiredGeneration == active.DesiredGeneration, "Providers did not publish through deployment group.");
            Check((await service.StatusAsync("production")) != null, "Missing status.");
            var races = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            {
                try
                {
                    await service.SaveDraftAsync("production", new(active.Revision, Sites()), "operator");
                    return true;
                }
                catch (ControllerConflictException)
                {
                    return false;
                }
            }));
            Check(races.Count(x => x) == 1, "Concurrent drafts lost CAS.");
            await Reject<ArgumentException>(() => repo.ReadAsync("../bad"));
            await Reject<ArgumentException>(() => repo.SaveAsync("local", new(2, "{}"), 0, "operator"));
            await Reject<ArgumentException>(() => repo.SaveAsync("local", new(1, "[]"), 0, "operator"));
            await Reject<ArgumentException>(() => repo.SaveAsync("local", new(1, "{\"value\":\"" + new string('x', 800000) + "\"}"), 0, "operator"));
            await Reject<ArgumentException>(() =>
{
    VisitorProviderProfileRules.Validate([new("website", "https://site.test", [null!])]);
    return Task.CompletedTask;
});
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } redis)
        {
            return;
        }

        await run("Visitor providers: pending callbacks, credential rotation, session invalidation, disable, and protected administration", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-providers-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var profile = GitHubLoginChecks.Profile(directory);
                profile.EnableLiveProviders = true;
                var configuration = GitHubLoginChecks.Configuration(profile, redis);
                configuration["RotatedSecret"] = "test-secret";
                var remote = new GitHubLoginChecks.GitHubHandler { User = "{\"id\":42,\"login\":\"visitor\"}" };
                await using var fixture = await RedirectChecks.Fixture.Start(trustedForwarding: true, configure: services =>
                {
                    services.AddWafishExternalLogin(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    services.AddWafishVisitorProviderAdministration();
                    services.Configure<OAuthOptions>(ExternalLoginCatalog.OidcScheme("website", "github"), option => option.Backchannel = new HttpClient(remote, false));
                });
                fixture.Client.DefaultRequestHeaders.Host = "site.test";
                fixture.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
                var admin = fixture.App.Services.GetRequiredService<VisitorProviderAdministration>();
                var manager = fixture.App.Services.GetRequiredService<VisitorProviderManager>();
                var catalog = fixture.App.Services.GetRequiredService<ExternalLoginCatalog>();
                const string endpoint = "/ops/api/visitor-providers/local";

                async Task<(string State, string Cookie)> Challenge()
                {
                    using var response = await fixture.Client.GetAsync("/_wafish/auth/login/github");
                    Check(response.StatusCode == HttpStatusCode.Redirect, "Live challenge failed: " + response.StatusCode);
                    var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
                    remote.Challenge = query["code_challenge"].ToString();
                    return (query["state"].ToString(), string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
                }

                async Task<HttpResponseMessage> Callback((string State, string Cookie) challenge)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/_wafish/auth/callback/website/github?code=" + Guid.NewGuid().ToString("N") + "&state=" + Uri.EscapeDataString(challenge.State));
                    request.Headers.Add("Cookie", challenge.Cookie);
                    return await fixture.Client.SendAsync(request);
                }
                using (var status = await fixture.Client.GetAsync(endpoint))
                    Check(status.IsSuccessStatusCode, "Provider status failed.");
                fixture.Client.DefaultRequestHeaders.Remove("X-Api-Key");
                using (var denied = await fixture.Client.GetAsync(endpoint))
                    Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Unprotected provider API.");
                fixture.Client.DefaultRequestHeaders.Add("X-Api-Key", "redirect-test-key");
                using (var import = await fixture.Client.PostAsJsonAsync(endpoint + "/import", new { expectedRevision = 0 }))
                    Check(import.IsSuccessStatusCode, "Explicit import failed.");
                using (var repeated = await fixture.Client.PostAsJsonAsync(endpoint + "/import", new { expectedRevision = 0 }))
                    Check(repeated.StatusCode == HttpStatusCode.Conflict, "Repeated import accepted.");
                using (var foreign = new HttpRequestMessage(HttpMethod.Post, endpoint + "/activate") { Content = JsonContent.Create(new { expectedRevision = 1 }) })
                {
                    foreign.Headers.Add("Origin", "https://attacker.test");
                    using var response = await fixture.Client.SendAsync(foreign);
                    Check(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, "Cross-origin provider write accepted: " + response.StatusCode);
                }
                var pending = await Challenge();
                var originalStamp = catalog.Stamp("website", "github");
                var draft = await admin.ReadAsync("local");
                draft.Draft[0].Providers[0].ClientSecretReference = "RotatedSecret";
                using (var saved = await fixture.Client.PutAsJsonAsync(endpoint, new { expectedRevision = draft.Revision, sites = draft.Draft }))
                    Check(saved.IsSuccessStatusCode, "Draft save failed.");
                draft = await admin.ReadAsync("local");
                using (var validation = await fixture.Client.PostAsJsonAsync(endpoint + "/validate", new { expectedRevision = draft.Revision, sites = draft.Draft }))
                    Check(validation.IsSuccessStatusCode, "Draft validation failed.");
                using (var activated = await fixture.Client.PostAsJsonAsync(endpoint + "/activate", new { expectedRevision = draft.Revision }))
                    Check(activated.IsSuccessStatusCode, "Provider activation failed.");
                Check(catalog.Stamp("website", "github") == originalStamp, "Credential rotation changed identity.");
                using var login = await Callback(pending);
                Check(login.StatusCode == HttpStatusCode.Redirect, "Pending callback lost its generation: " + login.StatusCode);
                var visitor = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor-website=")).Split(';')[0];
                fixture.Client.DefaultRequestHeaders.Add("Cookie", visitor);
                using (var session = await fixture.Client.GetAsync("/_wafish/auth/session"))
                    Check((await session.Content.ReadAsStringAsync()).Contains("\"authenticated\":true"), "Live session missing.");
                var disabled = await Challenge();
                draft = await admin.ReadAsync("local");
                draft.Draft[0].Providers[0].Enabled = false;
                draft = await admin.SaveDraftAsync("local", new(draft.Revision, draft.Draft), "operator");
                await admin.ActivateAsync("local", new(draft.Revision), "operator");
                using (var callback = await Callback(disabled))
                    Check(callback.StatusCode == HttpStatusCode.BadRequest, "Disabled provider completed callback.");
                using (var session = await fixture.Client.GetAsync("/_wafish/auth/session"))
                    Check((await session.Content.ReadAsStringAsync()).Contains("\"authenticated\":false"), "Disabled session remained valid.");
                using (var missing = await fixture.Client.GetAsync("/_wafish/auth/login/github"))
                    Check(missing.StatusCode == HttpStatusCode.NotFound, "Disabled provider offered login.");
                draft = await admin.ReadAsync("local");
                draft.Draft[0].Providers[0].Enabled = true;
                draft = await admin.SaveDraftAsync("local", new(draft.Revision, draft.Draft), "operator");
                await admin.ActivateAsync("local", new(draft.Revision), "operator");
                Check(catalog.Stamp("website", "github") != originalStamp, "Reenabled provider resurrected old identity sessions.");
                var previous = manager.ActiveGeneration;
                draft = await admin.ReadAsync("local");
                draft.Draft[0].Providers[0].ClientSecretReference = "MissingSecret";
                await Reject<ArgumentException>(() => admin.ValidateAsync("local", new(draft.Revision, draft.Draft)));
                Check(manager.ActiveGeneration == previous, "Invalid draft replaced active generation.");
                using (var invalid = await fixture.Client.PostAsJsonAsync(endpoint + "/validate", new { expectedRevision = draft.Revision, sites = new object[] { new { id = "website", origin = "http://site.test", providers = Array.Empty<object>() } } }))
                    Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid origin accepted.");
                draft.Draft[0] = draft.Draft[0] with { Providers = [] };
                draft = await admin.SaveDraftAsync("local", new(draft.Revision, draft.Draft), "operator");
                await admin.ActivateAsync("local", new(draft.Revision), "operator");
                using var chooser = await fixture.Client.GetAsync("/_wafish/auth/login");
                Check(chooser.IsSuccessStatusCode && !(await chooser.Content.ReadAsStringAsync()).Contains("github"), "Deleted provider retained.");
                await Reject<ArgumentException>(() => admin.ReadAsync("elsewhere"));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
        await run("Visitor providers: managed activation failure, route-only updates, and offline restoration", async () =>
        {
            using var certificates = ControllerChecks.Certificates.Create();
            var directory = Path.Combine(Path.GetTempPath(), "wafish-managed-providers-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                await using var controller = await ControllerChecks.Fixture.Controller(certificates, services =>
                    services.AddWafishVisitorProviderAdministration(new() { StartupProfiles = new() { ["production"] = Sites() } }));
                var fleet = controller.App.Services.GetRequiredService<ControllerService>();
                var state = await fleet.EnrollAsync(new(0, "one", "production", [certificates.Client.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256)], false), "operator");
                state = await fleet.PublishAsync(new(state.Revision, "production", new(1, 1, [], [], []), ["one"]), "operator");
                var admin = controller.App.Services.GetRequiredService<VisitorProviderAdministration>();
                var imported = await admin.ImportAsync("production", 0, "operator");
                await admin.ActivateAsync("production", new(imported.Revision, state.Revision, ["one"]), "operator");
                var desired = await admin.ReadAsync("production");
                var profile = GitHubLoginChecks.Profile(Path.Combine(directory, "keys"));
                profile.EnableLiveProviders = true;
                var configuration = GitHubLoginChecks.Configuration(profile, redis);

                void Configure(IServiceCollection services) => services.AddWafishExternalLogin(configuration,
                    new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });

                async Task Wait(Func<bool> predicate)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    while (!predicate())
                        await Task.Delay(25, timeout.Token);
                }
                var recovery = Path.Combine(directory, "state");
                await using (var gateway = await ControllerChecks.Fixture.Gateway(certificates, controller.Address, recovery, Configure))
                {
                    var report = gateway.App.Services.GetRequiredService<ManagedGatewayState>();
                    var manager = gateway.App.Services.GetRequiredService<VisitorProviderManager>();
                    await Wait(() => report.Report.Active == 2);
                    Check(manager.ActiveGeneration == desired.DesiredGeneration, "Managed provider generation did not activate.");
                    state = await fleet.ReadAsync();
                    state = await fleet.PublishAsync(new(state.Revision, "production", state.Groups.Single().Revisions.Last().Configuration, ["one"]), "operator");
                    await Wait(() => report.Report.Active == 3);
                    Check(manager.ActiveGeneration == desired.DesiredGeneration, "Route-only publication changed providers.");
                    desired.Draft[0].Providers[0].ClientSecretReference = "MissingSecret";
                    desired = await admin.SaveDraftAsync("production", new(desired.Revision, desired.Draft), "operator");
                    await admin.ActivateAsync("production", new(desired.Revision, state.Revision, ["one"]), "operator");
                    await Wait(() => report.Report.Outcome == "rejected");
                    Check(report.Report.Active == 3 && manager.ActiveGeneration != (await admin.ReadAsync("production")).DesiredGeneration, "Failed provider preparation changed active state.");
                }
                await controller.App.StopAsync();
                await using var offline = await ControllerChecks.Fixture.Gateway(certificates, controller.Address, recovery, Configure);
                await Wait(() => offline.App.Services.GetRequiredService<ManagedGatewayState>().Ready);
                Check(offline.App.Services.GetRequiredService<ManagedGatewayState>().Ready && offline.App.Services.GetRequiredService<VisitorProviderManager>().ActiveGeneration == desired.DesiredGeneration,
                    "Offline recovery lost the last active provider generation.");
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
        await run("Visitor providers: persisted restart, credential failure fallback, and active revision reporting", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-provider-restart-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var profile = GitHubLoginChecks.Profile(Path.Combine(directory, "keys"));
                profile.EnableLiveProviders = true;
                var configuration = GitHubLoginChecks.Configuration(profile, redis);
                configuration["Rotated"] = "test-secret";

                void Configure(IServiceCollection services)
                {
                    services.AddWafishExternalLogin(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    services.AddWafishVisitorProviderAdministration();
                }
                string generation;
                await using (var first = await RedirectChecks.Fixture.Start(directory: directory, configure: Configure))
                {
                    var admin = first.App.Services.GetRequiredService<VisitorProviderAdministration>();
                    var imported = await admin.ImportAsync("local", 0, "operator");
                    imported.Draft[0].Providers[0].ClientSecretReference = "Rotated";
                    var edited = await admin.SaveDraftAsync("local", new(imported.Revision, imported.Draft), "operator");
                    await admin.ActivateAsync("local", new(edited.Revision), "operator");
                    var active = await admin.ReadAsync("local");
                    generation = active.DesiredGeneration!;
                    await admin.SaveDraftAsync("local", new(active.Revision, active.Draft), "operator");
                }
                configuration["Rotated"] = null;
                await using (var fallback = await RedirectChecks.Fixture.Start(directory: directory, configure: Configure))
                    Check(fallback.App.Services.GetRequiredService<VisitorProviderManager>().ActiveGeneration == "startup", "Unavailable desired credentials did not retain a valid generation.");
                configuration["Rotated"] = "test-secret";
                configuration["GITHUB_CLIENT_SECRET"] = null;
                await using var restored = await RedirectChecks.Fixture.Start(directory: directory, configure: Configure);
                var manager = restored.App.Services.GetRequiredService<VisitorProviderManager>();
                Check(manager.ActiveGeneration == generation && manager.ActiveRevision == 3, "Draft revision was reported as active, or obsolete startup credentials blocked restoration.");
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
        await run("Visitor providers: leased replacement, candidate disposal, bounded history, and shutdown", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-provider-leases-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var profile = GitHubLoginChecks.Profile(directory);
                profile.EnableLiveProviders = true;
                var clock = new Clock();
                var backchannels = new List<Backchannel>();
                await using var fixture = await RedirectChecks.Fixture.Start(configure: services =>
                {
                    services.AddSingleton<TimeProvider>(clock);
                    services.AddWafishExternalLogin(GitHubLoginChecks.Configuration(profile, redis), new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    services.Configure<OAuthOptions>(ExternalLoginCatalog.OidcScheme("website", "github"), option =>
{
    var handler = new Backchannel();
    backchannels.Add(handler);
    option.Backchannel = new HttpClient(handler);
});
                    services.Configure<OpenIdConnectOptions>(ExternalLoginCatalog.OidcScheme("website", "github"), option => option.Configuration = new OpenIdConnectConfiguration
                    { Issuer = "https://issuer.test", AuthorizationEndpoint = "https://issuer.test/authorize", TokenEndpoint = "https://issuer.test/token", EndSessionEndpoint = "https://issuer.test/logout" });
                });
                var manager = fixture.App.Services.GetRequiredService<VisitorProviderManager>();

                VisitorProviderProfiles Candidate(long revision)
                {
                    var id = "generation-" + revision;
                    return new(revision, id, Sites(), [new(id, clock.GetUtcNow(), Sites(), Revision: revision)]);
                }
                var first = backchannels.Single();
                await using var requestScope = fixture.App.Services.CreateAsyncScope();
                var context = new DefaultHttpContext { RequestServices = requestScope.ServiceProvider };
                var lease = manager.Lease(context);
                await using (var preparation = manager.Prepare(Candidate(1)))
                    preparation.Commit();
                clock.Now += TimeSpan.FromMinutes(21);
                await using (var preparation = manager.Prepare(Candidate(2)))
                {
                }
                Check(!first.Disposed && backchannels.Last().Disposed, "Prepared or leased provider resources have wrong ownership.");
                lease.Dispose();
                Check(first.Disposed, "Retired generation did not drain.");
                await using var left = manager.Prepare(Candidate(2));
                await using var right = manager.Prepare(Candidate(2));
                left.Commit();
                await Reject<InvalidOperationException>(() =>
{
    right.Commit();
    return Task.CompletedTask;
});
                await right.DisposeAsync();
                await Reject<InvalidOperationException>(() =>
{
    left.Commit();
    return Task.CompletedTask;
});

                for (var revision = 3; revision <= 9; revision++)
                {
                    await using var preparation = manager.Prepare(Candidate(revision));
                    preparation.Commit();
                }

                await Reject<InvalidOperationException>(() =>
{
    manager.Prepare(Candidate(10));
    return Task.CompletedTask;
});
                clock.Now += TimeSpan.FromMinutes(21);
                await using (var same = manager.Prepare(Candidate(9)))
                    same.Commit();
                var altered = Candidate(9);
                altered.Generations[0].Sites[0].Providers[0].DisplayName = "changed";
                await Reject<ArgumentException>(() =>
{
    manager.Prepare(altered);
    return Task.CompletedTask;
});
                await Reject<ArgumentException>(() =>
{
    manager.Prepare(VisitorProviderProfiles.Empty);
    return Task.CompletedTask;
});
                var oidc = Candidate(10);

                foreach (var provider in oidc.Generations[0].Sites[0].Providers)
                {
                    provider.Type = "Oidc";
                    provider.Authority = "https://issuer.test";
                    provider.EnableProviderLogout = true;
                }

                await using (var prepared = manager.Prepare(oidc))
                    prepared.Commit();
                context.Request.Scheme = "https";
                context.Request.Host = new("site.test");
                await manager.ChallengeAsync(context, "website", "github", new() { RedirectUri = "/" });
                Check(context.Response.Headers.Location.ToString().StartsWith("https://issuer.test/authorize?"), "Live OIDC challenge failed.");
                var linking = new DefaultHttpContext { RequestServices = requestScope.ServiceProvider };
                linking.Request.Scheme = "https";
                linking.Request.Host = new("site.test");
                var linkingProperties = new AuthenticationProperties { RedirectUri = VisitorAccountLinking.Page };
                linkingProperties.Items[VisitorAccountLinking.LinkKey] = new string('A', 64);
                await manager.ChallengeAsync(linking, "website", "github", linkingProperties);
                var linkingQuery = QueryHelpers.ParseQuery(new Uri(linking.Response.Headers.Location.ToString()).Query);
                Check(linkingQuery["response_mode"] == "query" && linkingQuery["prompt"] == "login" && linkingQuery["max_age"] == "0", "OIDC linking omitted fresh GET callback proof.");
                var logout = new DefaultHttpContext { RequestServices = requestScope.ServiceProvider };
                logout.Request.Scheme = "https";
                logout.Request.Host = new("site.test");
                await manager.SignOutAsync(logout, "website", "github", new() { RedirectUri = "/" });
                var state = QueryHelpers.ParseQuery(new Uri(logout.Response.Headers.Location.ToString()).Query)["state"].ToString();
                var callback = new DefaultHttpContext { RequestServices = requestScope.ServiceProvider };
                callback.Request.Scheme = "https";
                callback.Request.Host = new("site.test");
                callback.Request.Path = "/_wafish/auth/signed-out/website/github";
                callback.Request.QueryString = new("?state=" + Uri.EscapeDataString(state));
                Check(await manager.CallbackAsync(callback, fixture.App.Services.GetRequiredService<ExternalLoginCatalog>().Site("website")) && callback.Response.StatusCode == 302,
                    "Live OIDC logout callback failed.");
                var finalLease = manager.Lease(context);
                var stop = manager.StopAsync(CancellationToken.None);
                Check(!stop.IsCompleted, "Shutdown disposed a leased generation.");
                finalLease.Dispose();
                await stop;
                Check(backchannels.All(c => c.Disposed), "Owned provider resources leaked.");
                await Reject<ObjectDisposedException>(() =>
{
    manager.Prepare(Candidate(12));
    return Task.CompletedTask;
});
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>
    /// Provides a controlled clock for clock checks.
    /// </summary>
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        /// <summary>
        /// Returns UTC now for the current operation.
        /// </summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Controls HTTP responses used by the backchannel checks.
    /// </summary>
    private sealed class Backchannel : HttpMessageHandler
    {
        internal bool Disposed;

        /// <summary>
        /// Sends backchannel to its target.
        /// </summary>
        /// <param name="request">The outgoing HTTP request and its headers.</param>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new InvalidOperationException("No provider network calls expected.");

        /// <summary>
        /// Releases resources held by backchannel according to the disposal mode.
        /// </summary>
        /// <param name="disposing">Whether to release managed resources as part of disposal.</param>
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}

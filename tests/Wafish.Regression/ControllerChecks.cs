using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wafish.Administration;
using Wafish.Administration.Management;
using Wafish.Dashboard.Infrastructure;
using Wafish.Runtime;
using Wafish.Runtime.Management;
using Wafish.Services;
using Wafish.Storage;
using Wafish.Storage.Sqlite;
using Yarp.ReverseProxy.Configuration;

/// <summary>
/// Verifies controller behavior in the regression runner.
/// </summary>
internal static class ControllerChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool condition, string message) => ClaimsTransformChecks.Check(condition, message);

    /// <summary>
    /// Handles config controller.
    /// </summary>
    /// <param name="path">The path used for controller.</param>
    private static ManagedConfiguration Config(string path = "/managed") => new(1, 1,
        [new RouteConfig { RouteId = "route", ClusterId = "cluster", Match = new RouteMatch { Path = path } }],
        [new ClusterConfig { ClusterId = "cluster", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = "http://127.0.0.1:1/" } } }], []);

    /// <summary>
    /// Rejects the supplied controller.
    /// </summary>
    /// <param name="action">The action used for controller.</param>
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
    /// Runs the regression scenarios for controller.
    /// </summary>
    /// <param name="run">The run used for controller.</param>
    public static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Controller: atomic storage, optimistic revisions, enrollment, rollout, certificate rotation, and revocation", async () =>
        {
            using var identity = Certificates.Create();
            await using var host = await Fixture.Controller(identity);
            var service = host.App.Services.GetRequiredService<ControllerService>();
            var repo = host.App.Services.GetRequiredService<IControllerRepository>();
            var state = await service.EnrollAsync(new(0, "one", "production", [identity.Client.GetCertHashString(HashAlgorithmName.SHA256)], false), "operator");
            using var second = identity.Leaf("second", false);
            state = await service.EnrollAsync(new(state.Revision, "two", "production", [second.GetCertHashString(HashAlgorithmName.SHA256)], false), "operator");
            await Reject<ControllerConflictException>(() => service.EnrollAsync(new(0, "stale", "production", [new string('A', 64)], false), "operator"));
            state = await service.PublishAsync(new(state.Revision, "production", Config(), ["one"]), "operator");
            Check(state.Gateways.Single(g => g.Id == "one").Desired == 1 && state.Gateways.Single(g => g.Id == "two").Desired == 0, "Canary escaped target.");
            var poll = await service.PollAsync("one", identity.Client, new(1, 0, 0, 0, "waiting"));
            Check(poll.Update?.Revision == 1 && poll.Observation == 1, "Assigned configuration missing.");
            await Reject<ControllerConflictException>(() => service.PollAsync("one", identity.Client, new(1, 0, 0, 0, "waiting")));
            await service.PollAsync("one", identity.Client, new(1, 1, 1, 1, "active", poll.Observation));
            state = await service.ReadAsync();
            state = await service.RolloutAsync(new(state.Revision, "production", 1, ["two"]), "operator");
            await Reject<ArgumentException>(() => service.PublishAsync(new(state.Revision, "production", Config() with { Protocol = 2 }, []), "operator"));
            await Reject<ArgumentException>(() => service.RolloutAsync(new(state.Revision, "production", 0, ["two"]), "operator"));
            using var rotated = identity.Leaf("rotated", false);
            state = await service.EnrollAsync(new(state.Revision, "one", "production", [rotated.GetCertHashString(HashAlgorithmName.SHA256)], false), "operator");
            await Reject<GatewayNotEnrolledException>(() => service.PollAsync("one", identity.Client, new(1, 1, 1, 1, "active", 2)));
            Check(service.Authenticate(state, "one", rotated).Id == "one", "Rotated certificate rejected.");
            state = await service.EnrollAsync(new(state.Revision, "one", "production", [rotated.GetCertHashString(HashAlgorithmName.SHA256)], true), "operator");
            await Reject<GatewayNotEnrolledException>(() => service.PollAsync("one", rotated, new(1, 1, 1, 1, "active", 2)));
            state = await service.PublishAsync(new(state.Revision, "production", Config("/rollback"), ["two"]), "operator");
            Check(state.Groups.Single().Revision == 2, "Rollback reused a revision.");
            Check(!await repo.WriteAsync(new(1, "{}"), 0, "operator", "stale"), "Repository accepted stale write.");
            Check((await repo.AuditAsync()).First().Revision == state.Revision, "Audit was not atomic.");
            await Reject<ArgumentException>(() => repo.WriteAsync(new(state.Revision + 1, "[]"), state.Revision, "operator", "invalid"));
            Check((await repo.ReadAsync()).Revision == state.Revision, "Rejected write changed state.");
        });
        await run("Managed configuration: stable identities, references, bindings, and protocol bounds", async () =>
        {
            var config = Config();
            var routeUid = StableUid.FromKey("route", "stable");
            var clusterUid = StableUid.FromKey("cluster", "stable");
            config = config with
            {
                RouteUids = new() { [routeUid] = "route" },
                ClusterUids = new() { [clusterUid] = "cluster" },
                Bindings = [new() { Id = "auth", PluginId = "external-login", Scope = Wafish.Storage.Entities.PluginBindingScope.Route, ScopeId = "route", RouteUid = routeUid, ConfigJson = "{\"site\":\"website\",\"clientSecretReference\":\"env:SECRET\"}" }]
            };
            ManagedConfigurationRules.Validate(config);

            foreach (var secret in new[] { "{\"clientSecret\":\"private\"}", "{\"authorization\":\"Bearer private\"}", "{\"nested\":[{\"password\":\"private\"}]}" })
            {
                config.Bindings[0].ConfigJson = secret;
                await Reject<ArgumentException>(() =>
{
    ManagedConfigurationRules.Validate(config);
    return Task.CompletedTask;
});
            }

            config.Bindings[0].ConfigJson = "{}";
            await Reject<ArgumentException>(() =>
{
    ManagedConfigurationRules.Validate(config with { RouteUids = new() { ["invalid"] = "route" } });
    return Task.CompletedTask;
});
            config.Bindings[0].RouteUid = new string('a', 32);
            await Reject<ArgumentException>(() =>
{
    ManagedConfigurationRules.Validate(config);
    return Task.CompletedTask;
});
            config.Bindings[0].RouteUid = routeUid;
            var credentialUrl = Config() with { Clusters = [new ClusterConfig { ClusterId = "cluster", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = "https://user:private@example.test" } } }] };
            await Reject<ArgumentException>(() =>
{
    ManagedConfigurationRules.Validate(credentialUrl);
    return Task.CompletedTask;
});
            await Reject<ArgumentException>(() =>
{
    ManagedConfigurationRules.Validate(Config() with { Routes = [Config().Routes[0], Config().Routes[0]] });
    return Task.CompletedTask;
});
            using var identity = Certificates.Create();
            var invalidOptions = new ManagedGatewayOptions { Controller = new("http://localhost/"), GatewayId = "one", Group = "production", StateDirectory = Path.GetTempPath(), ClientCertificate = () => identity.Client };
            await Reject<ArgumentException>(() =>
{
    new ServiceCollection().AddWafishManagedGateway(invalidOptions);
    return Task.CompletedTask;
});
            var services = new ServiceCollection();
            services.AddWafishRuntime();
            await Reject<InvalidOperationException>(() =>
{
    services.AddWafishController();
    return Task.CompletedTask;
});
            var controllerServices = new ServiceCollection();
            controllerServices.AddWafishController();
            await Reject<InvalidOperationException>(() =>
{
    controllerServices.AddWafishRuntime();
    return Task.CompletedTask;
});
        });
        await run("Controller: HTTPS client certificates, administration permissions, wire bounds, and runtime separation", async () =>
        {
            using var identity = Certificates.Create();
            await using var host = await Fixture.Controller(identity);
            Check(host.App.Services.GetService<IGatewaySnapshotPublisher>() == null, "Controller started local runtime.");
            var service = host.App.Services.GetRequiredService<ControllerService>();
            await service.EnrollAsync(new(0, "one", "production", [identity.Client.GetCertHashString(HashAlgorithmName.SHA256)], false), "operator");
            using var client = identity.Http(host.Address);
            using (var anonymous = await client.GetAsync("/ops/api/fleet"))
                Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "Administration exposed state.");
            using (var bootstrap = await client.GetFromJsonAsync<JsonDocument>("/ops/api/console/v1/bootstrap"))
            {
                Check(bootstrap!.RootElement.GetProperty("authMode").GetString() == "ApiKey", "Console bootstrap omitted sign-in settings.");
            }
            using (var denied = await client.GetAsync("/ops/api/console/v1/capabilities"))
            {
                Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Console exposed features before authentication.");
            }
            client.DefaultRequestHeaders.Add("X-Api-Key", Fixture.Key);
            using (var capabilities = await client.GetFromJsonAsync<JsonDocument>("/ops/api/console/v1/capabilities"))
            {
                Check(capabilities!.RootElement.GetProperty("role").GetString() == "controller", "Console did not identify its controller.");
            }
            using (var status = await client.GetAsync("/ops/api/fleet"))
                Check(status.IsSuccessStatusCode, "Authorized status rejected.");
            using (var status = await client.GetAsync("/ops/api/fleet/status"))
                Check(status.IsSuccessStatusCode, "Rollout status rejected.");
            using (var audit = await client.GetAsync("/ops/api/fleet/audit"))
                Check(audit.IsSuccessStatusCode, "Audit rejected.");
            using (var publish = await client.PostAsJsonAsync("/ops/api/fleet/publish", new ControllerPublish(1, "production", Config(), ["one"])))
                Check(publish.IsSuccessStatusCode, "Publication rejected.");
            var privileged = Config() with { VisitorProviders = Wafish.Plugin.ExternalLogin.VisitorProviderProfiles.Empty };
            using (var rejected = await client.PostAsJsonAsync("/ops/api/fleet/publish", new ControllerPublish(2, "production", privileged, [])))
            {
                Check(rejected.StatusCode == HttpStatusCode.BadRequest, "Generic publication changed credential-managed profiles.");
            }
            using (var rollout = await client.PostAsJsonAsync("/ops/api/fleet/rollout", new ControllerRollout(2, "production", 1, ["one"])))
                Check(rollout.IsSuccessStatusCode, "Rollout rejected.");
            using (var staleWrite = await client.PostAsJsonAsync("/ops/api/fleet/rollout", new ControllerRollout(2, "production", 1, ["one"])))
                Check(staleWrite.StatusCode == HttpStatusCode.Conflict, "Stale rollout accepted.");
            using (var invalidBody = await client.PostAsync("/ops/api/fleet/enroll", new StringContent("not JSON")))
                Check(invalidBody.StatusCode == HttpStatusCode.BadRequest, "Wrong body type accepted.");
            using (var poll = await client.PostAsJsonAsync("/_wafish/management/v1/gateways/one/poll", new GatewayReport(1, 0, 0, 0, "waiting")))
                Check(poll.IsSuccessStatusCode, "Enrolled TLS gateway rejected.");
            using (var stale = await client.PostAsJsonAsync("/_wafish/management/v1/gateways/one/poll", new GatewayReport(1, 0, 0, 0, "waiting")))
                Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale report accepted.");
            using (var status = await client.GetAsync("/_wafish/management/v1/gateways/one/state"))
                Check(status.IsSuccessStatusCode, "Observation recovery failed.");
            using (var unknown = await client.PostAsJsonAsync("/_wafish/management/v1/gateways/unknown/poll", new GatewayReport(1, 0, 0, 0, "waiting")))
                Check(unknown.StatusCode == HttpStatusCode.Forbidden, "Unknown certificate mapping accepted.");
            client.DefaultRequestHeaders.Add("Origin", "https://attacker.test");
            using (var origin = await client.PostAsJsonAsync("/ops/api/fleet/enroll", new { }))
                Check(origin.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, "Cross-origin admin mutation accepted.");
            using (var origin = await client.GetAsync("/_wafish/management/v1/gateways/one/state"))
                Check(origin.StatusCode == HttpStatusCode.Forbidden, "Browser management access accepted.");
            client.DefaultRequestHeaders.Remove("Origin");
            using (var invalid = await client.PostAsJsonAsync("/ops/api/fleet/publish", new { unsupported = true }))
                Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Unknown wire members accepted.");
            var options = host.App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<DashboardOptions>>().Value;
            options.Auth.Permissions = [Wafish.Dashboard.Infrastructure.Auth.DashboardPermission.Read];
            using (var denied = await client.PostAsJsonAsync("/ops/api/fleet/enroll", new { }))
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "Permission denied enrollment accepted.");
        });
        await run("Controller: inspection ownership, capability negotiation, expiry, and permissions", async () =>
        {
            using var certificates = Certificates.Create();
            var clock = new ReviewReleaseChecks.ManualTime();
            clock.Advance(DateTimeOffset.UtcNow - clock.GetUtcNow());
            await using var host = await Fixture.Controller(certificates, services => services.AddSingleton<TimeProvider>(clock));
            var controller = host.App.Services.GetRequiredService<ControllerService>();
            var fingerprint = certificates.Client.GetCertHashString(HashAlgorithmName.SHA256);
            await controller.EnrollAsync(new(0, "one", "prod", [fingerprint], false), "operator");
            using var client = certificates.Http(host.Address);
            client.DefaultRequestHeaders.Add("X-Api-Key", Fixture.Key);
            const string path = "/ops/api/fleet/one/inspections";
            async Task<JsonElement> StartAsync()
            {
                using var response = await client.PostAsJsonAsync(path, new { });
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            Check((await StartAsync()).GetProperty("status").GetString() == "offline", "Unseen gateway accepted inspection.");
            await controller.PollAsync("one", certificates.Client, new(1, 0, 0, 0, "waiting"), default);
            Check((await StartAsync()).GetProperty("status").GetString() == "unsupported", "Legacy gateway accepted inspection.");

            using var poll = new HttpRequestMessage(HttpMethod.Post, "/_wafish/management/v1/gateways/one/poll")
            {
                Content = JsonContent.Create(new GatewayReport(1, 0, 0, 0, "waiting", 1))
            };
            poll.Headers.Add("Wafish-Inspection-Version", "1");
            using var polled = await client.SendAsync(poll);
            polled.EnsureSuccessStatusCode();
            var ticket = (await StartAsync()).GetProperty("id").GetGuid();
            Check(ticket == (await StartAsync()).GetProperty("id").GetGuid(), "Duplicate pending request.");
            var upload = $"/_wafish/management/v1/gateways/one/inspections/{ticket}";
            using (var invalid = await client.PostAsJsonAsync(upload, new { unknown = 1 }))
            {
                Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Inspection accepted an unknown result schema.");
            }
            client.DefaultRequestHeaders.Add("Origin", "https://example.test");
            using (var rejected = await client.PostAsJsonAsync(upload, new { }))
            {
                Check(rejected.StatusCode == HttpStatusCode.Forbidden, "Browser result upload accepted.");
            }
            client.DefaultRequestHeaders.Remove("Origin");
            using (var unknown = await client.PostAsJsonAsync(upload.Replace("/one/", "/other/"), new { }))
            {
                Check(unknown.StatusCode == HttpStatusCode.Forbidden, "Result accepted for a different gateway.");
            }
            using (var withoutCertificate = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificates.Trusted(certificate!)
            }) { BaseAddress = host.Address })
            using (var rejected = await withoutCertificate.PostAsJsonAsync(upload, new { }))
            {
                Check(rejected.StatusCode == HttpStatusCode.Unauthorized, "Result accepted without a client certificate.");
            }
            var options = host.App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<DashboardOptions>>().Value;
            options.Auth.Permissions = [];
            using (var denied = await client.GetAsync($"{path}/{ticket}"))
            {
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "Inspection read permission ignored.");
            }
            options.Auth.Permissions = null;
            options.Auth.AuthorizeRequest = context =>
            {
                context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim("sub", "other-operator")], "test"));
                return Task.FromResult(true);
            };
            var other = await client.GetFromJsonAsync<JsonElement>($"{path}/{ticket}");
            Check(other.GetProperty("status").GetString() == "expired", "Another operator could read the request.");
            options.Auth.AuthorizeRequest = null;
            clock.Advance(TimeSpan.FromMinutes(11));
            var expired = await client.GetFromJsonAsync<JsonElement>($"{path}/{ticket}");
            Check(expired.GetProperty("status").GetString() == "expired", "Expired inspection remained visible.");
        });
        await run("Managed gateway: polling, rejected updates, offline restart, durable recovery, and readiness", async () =>
        {
            using var identity = Certificates.Create();
            await using var controller = await Fixture.Controller(identity);
            var service = controller.App.Services.GetRequiredService<ControllerService>();
            var state = await service.EnrollAsync(new(0, "one", "production", [identity.Client.GetCertHashString(HashAlgorithmName.SHA256)], false), "operator");
            var backendBuilder = WebApplication.CreateBuilder();
            backendBuilder.Logging.ClearProviders();
            backendBuilder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var backend = backendBuilder.Build();
            backend.MapGet("/managed", () => "managed-upstream");
            await backend.StartAsync();
            var config = Config() with
            {
                Clusters = [new ClusterConfig { ClusterId = "cluster", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = backend.Urls.Single() + "/" } } }],
                Bindings = [new() { Id = "compression", PluginId = "compression", Scope = Wafish.Storage.Entities.PluginBindingScope.Route, ScopeId = "route", ConfigJson = "{\"enabled\":true}" }]
            };
            state = await service.PublishAsync(new(state.Revision, "production", config, ["one"]), "operator");
            var directory = Path.Combine(Path.GetTempPath(), "wafish-managed-" + Guid.NewGuid().ToString("N"));

            try
            {
                await using (var gateway = await Fixture.Gateway(identity, controller.Address, directory))
                {
                    var status = gateway.App.Services.GetRequiredService<ManagedGatewayState>();
                    await Until(() => status.Ready);
                    Check(status.Report.Active == 1, "Poll did not activate revision.");
                    using var publicCertificate = X509CertificateLoader.LoadCertificate(identity.Client.RawData);
                    await Reject<InvalidOperationException>(() =>
                    {
                        using var client = GatewayInspectionWorker.CreateClient(gateway.App.Services.GetRequiredService<ManagedGatewayOptions>(), publicCertificate);
                        return Task.CompletedTask;
                    });
                    Check(gateway.App.Services.GetRequiredService<IGatewaySnapshotPublisher>().Current.Routes.Single().Match.Path == "/managed", "Compiled route missing.");
                    var activator = gateway.App.Services.GetRequiredService<ManagedGatewayActivator>();
                    await Reject<ArgumentException>(() => activator.ApplyAsync(new("wrong", 2, Config()), true, default));
                    await Reject<ArgumentException>(() => activator.ApplyAsync(new("production", 2, Config() with { Routes = [new RouteConfig { RouteId = "route", ClusterId = "missing", Match = new RouteMatch { Path = "/bad" } }] }), true, default));
                    Check(status.Report.Active == 1, "Rejected candidate replaced active revision.");
                    await Until(() => File.Exists(Path.Combine(directory, "managed-active.json")));
                    using var proxy = new HttpClient { BaseAddress = gateway.Address };
                    Check(await proxy.GetStringAsync("/managed") == "managed-upstream", "Managed gateway did not forward.");
                    Check((await proxy.GetAsync("/ready")).IsSuccessStatusCode, "Active configuration is not ready.");
                    using var admin = identity.Http(controller.Address);
                    admin.DefaultRequestHeaders.Add("X-Api-Key", Fixture.Key);
                    var logs = gateway.App.Services.GetRequiredService<IProxyLogRepository>();
                    await logs.WriteBatchAsync([new()
                    {
                        Timestamp = DateTime.UtcNow.ToString("O"),
                        EventType = "ProxyResponse",
                        StatusCode = 503,
                        ElapsedMs = 23,
                        UpstreamPath = "/private-inspection-marker"
                    }], [new() { ResponseBody = "private-inspection-marker" }]);
                    using var requested = await admin.PostAsJsonAsync("/ops/api/fleet/one/inspections", new { });
                    using var ticket = JsonDocument.Parse(await requested.Content.ReadAsStringAsync());
                    var inspectionId = ticket.RootElement.GetProperty("id").GetGuid();
                    var inspected = false;
                    for (var attempt = 0; attempt < 100 && !inspected; attempt++)
                    {
                        using var reply = await admin.GetFromJsonAsync<JsonDocument>($"/ops/api/fleet/one/inspections/{inspectionId}");
                        if (reply!.RootElement.GetProperty("status").GetString() == "complete")
                        {
                            var snapshot = reply.RootElement.GetProperty("result");
                            Check(snapshot.GetProperty("activeRevision").GetInt64() == 1 &&
                                snapshot.GetProperty("routes")[0].GetProperty("route").GetString() == "route", "Wrong managed inspection.");
                            var entry = snapshot.GetProperty("recentLogs").EnumerateArray().Single(log => log.GetProperty("statusCode").GetInt32() == 503);
                            Check(entry.GetProperty("elapsedMs").GetDouble() == 23 && entry.EnumerateObject().Count() == 3,
                                "Inspection log did not contain only the timestamp, status code, and duration.");
                            Check(snapshot.GetProperty("lastFiveMinutes").GetProperty("errors").GetInt64() >= 1 &&
                                !snapshot.GetRawText().Contains("private-inspection-marker", StringComparison.Ordinal),
                                "Inspection lost aggregate traffic or exposed private request data.");
                            inspected = true;
                        }
                        else
                        {
                            await Task.Delay(100);
                        }
                    }
                    Check(inspected, "Outbound gateway inspection did not complete.");
                    await controller.App.StopAsync();
                    Check(await proxy.GetStringAsync("/managed") == "managed-upstream", "Controller shutdown interrupted traffic.");
                }
                await controller.App.StopAsync();
                await using (var recovered = await Fixture.Gateway(identity, controller.Address, directory))
                {
                    var status = recovered.App.Services.GetRequiredService<ManagedGatewayState>();
                    await Until(() => status.Ready);
                    Check(status.Report.Active == 1, "Disconnected restart lost durable configuration.");
                    using var proxy = new HttpClient { BaseAddress = recovered.Address };
                    Check(await proxy.GetStringAsync("/managed") == "managed-upstream", "Recovered gateway did not forward.");
                }
                File.WriteAllText(Path.Combine(directory, "managed-active.json"), "invalid");
                await using var cold = await Fixture.Gateway(identity, controller.Address, directory);
                await Task.Delay(100);
                Check(!cold.App.Services.GetRequiredService<ManagedGatewayState>().Ready, "Corrupt recovery configuration became ready.");
                using var coldClient = new HttpClient { BaseAddress = cold.Address };
                using var notReady = await coldClient.GetAsync("/ready");
                Check(notReady.StatusCode == HttpStatusCode.ServiceUnavailable, "Unconfigured gateway reported healthy.");
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }
        });
    }

    /// <summary>
    /// Waits for the expected controller state.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition())
            await Task.Delay(25, timeout.Token);
    }

    /// <summary>
    /// Coordinates fixture operations for the test host.
    /// </summary>
    /// <param name="app">The app included in this fixture.</param>
    /// <param name="directory">The directory included in this fixture.</param>
    internal sealed class Fixture(WebApplication app, string directory) : IAsyncDisposable
    {
        public const string Key = "controller-regression-secret-key";
        public WebApplication App => app;
        public Uri Address => new(app.Urls.Single());

        /// <summary>
        /// Handles controller fixture.
        /// </summary>
        /// <param name="certificates">The certificates used for fixture.</param>
        /// <param name="configure">The optional configure for this operation.</param>
        /// <param name="map">The optional map for this operation.</param>
        public static async Task<Fixture> Controller(Certificates certificates, Action<IServiceCollection>? configure = null, Action<WebApplication>? map = null, Action<ConfigurationManager>? settings = null)
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-controller-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var builder = Builder(directory);
            settings?.Invoke(builder.Configuration);
            builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(https =>
            {
                https.ServerCertificate = certificates.Server;
                https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
                https.ClientCertificateValidation = (certificate, _, _) => certificates.Trusted(certificate);
            })));
            builder.Services.AddWafishController(options =>
{
    options.RoutePrefix = "ops";
    options.Auth.AuthMode = DashboardAuthMode.ApiKey;
    options.Auth.ApiKey = Key;
});
            configure?.Invoke(builder.Services);
            var app = builder.Build();
            app.MapWafishController();
            map?.Invoke(app);
            await app.StartAsync();
            return new(app, directory);
        }

        /// <summary>
        /// Handles gateway fixture.
        /// </summary>
        /// <param name="certificates">The certificates used for fixture.</param>
        /// <param name="controller">The controller used for fixture.</param>
        /// <param name="stateDirectory">The state directory used for fixture.</param>
        /// <param name="configure">The optional configure for this operation.</param>
        public static async Task<Fixture> Gateway(Certificates certificates, Uri controller, string stateDirectory, Action<IServiceCollection>? configure = null, Action<ConfigurationManager>? settings = null)
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-gateway-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var builder = Builder(directory);
            settings?.Invoke(builder.Configuration);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddWafishManagedGateway(new()
            {
                Controller = controller,
                GatewayId = "one",
                Group = "production",
                StateDirectory = stateDirectory,
                PollInterval = TimeSpan.FromSeconds(1),
                ClientCertificate = () => X509CertificateLoader.LoadPkcs12(certificates.Client.Export(X509ContentType.Pfx), null),
                ControllerTrustRoots = [certificates.Root],
                RevocationMode = X509RevocationMode.NoCheck
            });
            configure?.Invoke(builder.Services);
            var app = builder.Build();
            app.UseWafishRuntime();
            app.MapWafishProxy();
            app.MapHealthChecks("/ready");
            await app.StartAsync();
            return new(app, directory);
        }

        /// <summary>
        /// Handles builder fixture.
        /// </summary>
        /// <param name="directory">The directory used for fixture.</param>
        private static WebApplicationBuilder Builder(string directory)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ContentRootPath = directory });
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:Storage:Sqlite:ConnectionString"] = "Data Source=" + Path.Combine(directory, "store.db"),
                ["Gateway:ControlPlane:AuthMode"] = "ApiKey",
                ["Gateway:ControlPlane:ApiKey"] = Key
            });
            builder.Services.AddWafishStorage();
            return builder;
        }

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// Coordinates certificates operations for the test host.
    /// </summary>
    internal sealed class Certificates : IDisposable
    {
        public required X509Certificate2 Root { get; init; }
        public X509Certificate2 Server { get; private set; } = null!;
        public X509Certificate2 Client { get; private set; } = null!;

        /// <summary>
        /// Creates certificates from the supplied inputs.
        /// </summary>
        public static Certificates Create()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Wafish test root", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            var result = new Certificates { Root = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2)) };
            result.Server = result.Leaf("localhost", true);
            result.Client = result.Leaf("gateway", false);
            return result;
        }

        /// <summary>
        /// Handles leaf certificates.
        /// </summary>
        /// <param name="name">The name used for certificates.</param>
        /// <param name="server">The server used for certificates.</param>
        public X509Certificate2 Leaf(string name, bool server)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2") }, true));
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
            using var cert = request.Create(Root, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(16));
            return cert.CopyWithPrivateKey(key);
        }

        /// <summary>
        /// Checks the conditions for trusted certificates.
        /// </summary>
        /// <param name="certificate">The certificate used for certificates.</param>
        public bool Trusted(X509Certificate2 certificate)
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(Root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return chain.Build(certificate);
        }

        /// <summary>
        /// Handles HTTP certificates.
        /// </summary>
        /// <param name="address">The address used for certificates.</param>
        public HttpClient Http(Uri address)
        {
            var handler = new HttpClientHandler();
            handler.ClientCertificates.Add(Client);
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) => certificate != null && (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) == 0 && Trusted(certificate);
            return new(handler) { BaseAddress = address };
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Client.Dispose();
            Server.Dispose();
            Root.Dispose();
        }
    }
}

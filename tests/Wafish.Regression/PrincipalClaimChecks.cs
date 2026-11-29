using System.Collections.Immutable;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Wafish.Plugin.ExternalLogin;
using Wafish.Plugin.ClaimsTransform;
using Wafish.Dashboard.Infrastructure.Plugin;
using Wafish.Services;
using Wafish.Storage;
using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

/// <summary>
/// Verifies principal claim behavior in the regression runner.
/// </summary>
internal static class PrincipalClaimChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="value">The value used for principal claim.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool value, string message) => ClaimsTransformChecks.Check(value, message);

    /// <summary>
    /// Runs the regression scenarios for principal claim.
    /// </summary>
    /// <param name="run">The run used for principal claim.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Principal claims: cloned identities, issuer provenance, roles, and bounded rules", () =>
        {
            var legacyJson = JsonSerializer.Serialize(new ClaimsTransformOptions { Mappings = [new("sub", ClaimTarget.Header, "X-User")] }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Check(!legacyJson.Contains("principalRules", StringComparison.Ordinal), "Default principal options changed the schema 1 wire contract.");
            var identity = new ClaimsIdentity([new("name", "Visitor", ClaimValueTypes.String, "trusted"),
                new("permission", "orders.read", ClaimValueTypes.String, "trusted"), new("role", "reader")], "test", "name", "role");
            var principal = new ClaimsPrincipal(identity);
            var config = ClaimsTransformCompiler.Compile(new()
            {
                PrincipalRules = [new(PrincipalClaimAction.Add, "test", "scope", SourceClaim: "permission", SourceIssuer: "trusted"),
                    new(PrincipalClaimAction.Replace, "test", "role", Value: "writer"),
                    new(PrincipalClaimAction.Remove, "test", "permission", Issuer: "trusted")]
            });
            var result = PrincipalClaimTransformer.Evaluate(config.PrincipalRules, principal);
            Check(result.ErrorStatus == null && result.Principal.IsInRole("writer") && result.Principal.Identity!.Name == "Visitor", "Principal rules or identity semantics failed.");
            Check(principal.IsInRole("reader") && principal.HasClaim("permission", "orders.read") && !principal.HasClaim(c => c.Type == "scope"), "Shared identity mutated.");
            var generated = result.Principal.FindFirst("scope")!;
            Check(generated.Issuer == PrincipalClaimTransformer.Issuer && generated.OriginalIssuer == "trusted" && generated.Properties["wafish:source-issuer"] == "trusted", "Issuer provenance lost.");
            Check(!result.Principal.HasClaim(c => c.Type == "permission"), "Remove failed.");
            Check(PrincipalClaimTransformer.Evaluate(config.PrincipalRules, new()).ErrorStatus == 401, "Anonymous principal gained authentication.");
            Check(PrincipalClaimTransformer.Evaluate(config.PrincipalRules, new(new[] { identity, new ClaimsIdentity(identity) })).ErrorStatus == 403, "Ambiguous identity accepted.");
            Check(PrincipalClaimTransformer.Evaluate([new(PrincipalClaimAction.Add, "missing", "scope", Value: "x", Required: false)], principal).ErrorStatus == null, "Optional identity rejected.");
            Check(PrincipalClaimTransformer.Evaluate([new(PrincipalClaimAction.Remove, "test", "absent")], principal).ErrorStatus == 403, "Required missing target accepted.");
            Check(PrincipalClaimTransformer.Evaluate([new(PrincipalClaimAction.Add, "test", "scope", SourceClaim: "missing", Required: false)], principal).ErrorStatus == null, "Optional source rejected.");
            var many = Enumerable.Range(0, 5).Select(i => new PrincipalClaimRule(PrincipalClaimAction.Add, "test", "big" + i, Value: new string('x', 4096))).ToImmutableArray();
            Check(PrincipalClaimTransformer.Evaluate(many, principal).ErrorStatus == 403, "Principal output budget bypassed.");

            foreach (var rule in new[] {
                new PrincipalClaimRule(PrincipalClaimAction.Add, "", "scope", Value: "x"),
                new PrincipalClaimRule(PrincipalClaimAction.Add, "test", "scope"),
                new PrincipalClaimRule(PrincipalClaimAction.Add, "test", "scope", Value: "x", SourceClaim: "permission"),
                new PrincipalClaimRule(PrincipalClaimAction.Remove, "test", "scope", Value: "x"),
                new PrincipalClaimRule(PrincipalClaimAction.Add, "test", "scope", Value: "x", SourceIssuer: "trusted") })
            {
                try
                {
                    ClaimsTransformCompiler.Compile(new() { PrincipalRules = [rule] });
                    throw new Exception("Invalid principal rule accepted.");
                }
                catch (ArgumentException)
                {
                }
            }

            var support = new RoutePolicyPipelineSupport();
            support.DisablePrincipalTransformation();

            try
            {
                new ClaimsTransformCompiler(support).Compile(new("unsupported", "claims-transform", PluginBindingScope.Route, "r",
                    """{"principalRules":[{"action":"Add","authenticationType":"test","claim":"scope","value":"read"}]}""", 2, 1, 0), new() { RouteId = "r" });
                throw new Exception("Unsupported authentication pipeline accepted principal rules.");
            }
            catch (ArgumentException)
            {
            }

            return Task.CompletedTask;
        });
        await run("Principal claims: selected scheme transforms before native and route authorization", async () =>
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var backend = builder.Build();
            var calls = 0;
            backend.MapGet("/{**path}", (HttpContext context) =>
{
    calls++;
    return Results.Text(context.Request.Headers["X-Permission"].ToString());
});
            await backend.StartAsync();
            await using var fixture = await RedirectChecks.Fixture.Start(services =>
            {
                services.AddSingleton<AuthenticationPause>();
                services.AddTransient<IClaimsTransformation, PausingTransformation>();
                services.AddAuthentication("default-test").AddScheme<AuthenticationSchemeOptions, ClaimsTransformChecks.TestAuthentication>("default-test", _ => { })
                    .AddScheme<AuthenticationSchemeOptions, ClaimsTransformChecks.TestAuthentication>("selected-test", _ => { });
                services.AddAuthorization(options => options.AddPolicy("transformed", policy => policy.AddAuthenticationSchemes("selected-test")
                    .RequireAuthenticatedUser().RequireClaim("permission", "allow")));
            });
            var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
            Check((await routes.TryAddClusterConfig(new() { ClusterId = "principal", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = backend.Urls.Single() } } })).Success, "Principal cluster failed.");
            Check((await routes.TryAddRouteConfig(new() { RouteId = "principal", ClusterId = "principal", AuthorizationPolicy = "transformed", Match = new() { Path = "/principal" } })).Success, "Principal route failed.");
            var stored = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == "principal");
            var binding = new PluginBindingEntity
            {
                PluginId = "claims-transform",
                PluginVersion = "1.0",
                Scope = PluginBindingScope.Route,
                ScopeId = "principal",
                RouteUid = stored.RouteUid,
                SchemaVersion = 2,
                ConfigJson = """{"principalRules":[{"action":"Add","authenticationType":"selected-test","claim":"permission","value":"allow"}],"mappings":[{"claim":"permission","target":"Header","name":"X-Permission"}]}"""
            };
            await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(binding);
            await fixture.Bind("principal", "route-authorization", """{"claims":[{"type":"permission","allowedValues":["allow"]}]}""");
            await InternalRouteExecutionChecks.WaitReady(fixture);
            var endpoint = fixture.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.Single(e => e.Metadata.GetMetadata<Yarp.ReverseProxy.Model.RouteModel>()?.Config.RouteId == "principal");
            var shared = new ClaimsPrincipal(new ClaimsIdentity([new("sub", "visitor")], "selected-test"));
            var context = new DefaultHttpContext { User = shared };
            context.SetEndpoint(endpoint);
            var transformer = new PrincipalClaimTransformer();
            Check(transformer.Transform(context) == null, "Initial transformation failed.");
            var transformed = context.User;
            Check(transformer.Transform(context) == null && ReferenceEquals(context.User, transformed), "Repeated transformation was not idempotent.");
            Check(!shared.HasClaim(c => c.Type == "permission") && !PrincipalClaimTransformer.CloneAuthenticatedPrincipal(context).HasClaim(c => c.Type == "permission"), "Parent transformation leaked into child identity.");
            using var request = new HttpRequestMessage(HttpMethod.Get, "/principal");
            request.Headers.Add("X-Test-Identity", "visitor");
            using var response = await fixture.Client.SendAsync(request);
            Check(response.StatusCode == HttpStatusCode.OK && await response.Content.ReadAsStringAsync() == "allow", "Principal did not reach authorization/forwarding: " + response.StatusCode);
            using var anonymous = await fixture.Client.GetAsync("/principal");
            Check(anonymous.StatusCode == HttpStatusCode.Unauthorized && calls == 1, "Anonymous principal reached backend.");
            var pause = fixture.App.Services.GetRequiredService<AuthenticationPause>();
            pause.Enabled = true;
            using var pendingRequest = new HttpRequestMessage(HttpMethod.Get, "/principal");
            pendingRequest.Headers.Add("X-Test-Identity", "visitor");
            var pending = fixture.Client.SendAsync(pendingRequest);

            try
            {
                await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                binding.ConfigJson = binding.ConfigJson.Replace("\"allow\"", "\"deny\"", StringComparison.Ordinal);
                await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(binding);
                await InternalRouteExecutionChecks.WaitReady(fixture);
            }
            finally
            {
                pause.Enabled = false;
                pause.Release.TrySetResult();
            }

            using var pinned = await pending;
            Check(pinned.StatusCode == HttpStatusCode.OK && await pinned.Content.ReadAsStringAsync() == "allow", "Configuration replacement changed an authenticated request.");
            using var newRequest = new HttpRequestMessage(HttpMethod.Get, "/principal");
            newRequest.Headers.Add("X-Test-Identity", "visitor");
            using var denied = await fixture.Client.SendAsync(newRequest);
            Check(denied.StatusCode == HttpStatusCode.Forbidden && calls == 2, "New request did not use replacement policy.");
            await backend.StopAsync();
        });
        await run("Principal claims: default authentication and host transformation precede native policies", async () =>
        {
            await using var fixture = await RedirectChecks.Fixture.Start(services =>
            {
                services.AddAuthentication("host-test").AddScheme<AuthenticationSchemeOptions, ClaimsTransformChecks.TestAuthentication>("host-test", _ => { });
                services.AddTransient<IClaimsTransformation, HostTransformation>();
                services.AddAuthorization(options => options.AddPolicy("mapped", policy => policy.RequireClaim("mapped", "host")));
            });
            var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();

            foreach (var native in new[] { true, false })
            {
                var id = "principal-redirect-" + native;
                Check((await routes.TryAddRouteConfig(new() { RouteId = id, AuthorizationPolicy = native ? "mapped" : null, Match = new() { Path = "/" + id } })).Success, "Redirect route failed.");
                await fixture.Bind(id, "redirect", """{"target":"/allowed"}""");
                var route = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == id);
                var mutation = fixture.App.Services.GetRequiredService<IPluginBindingMutationService>();
                await mutation.UpsertAsync(new()
                {
                    PluginId = "claims-transform",
                    PluginVersion = "1.0",
                    Scope = PluginBindingScope.Route,
                    ScopeId = route.RouteId,
                    RouteUid = route.RouteUid,
                    SchemaVersion = 2,
                    ConfigJson = """{"principalRules":[{"action":"Add","authenticationType":"host-test","claim":"mapped","sourceClaim":"host-added"}]}"""
                });
                await InternalRouteExecutionChecks.WaitReady(fixture);
                using var request = new HttpRequestMessage(HttpMethod.Get, "/" + id);
                request.Headers.Add("X-Test-Identity", "visitor");
                using var response = await fixture.Client.SendAsync(request);
                Check((int)response.StatusCode == 307 && response.Headers.Location?.OriginalString == "/allowed", "Host transformation or early redirect policy failed: " + response.StatusCode);
                using var anonymous = await fixture.Client.GetAsync("/" + id);
                Check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "Unauthenticated redirect bypassed principal rules.");
            }
        });
        await run("Principal claims: internal children transform independently without changing their parent", async () =>
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var backend = builder.Build();
            backend.MapGet("/{**path}", (HttpContext c) => Results.Text(c.Request.Headers["X-Role"].ToString()));
            await backend.StartAsync();
            await using var fixture = await RedirectChecks.Fixture.Start();
            var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
            Check((await routes.TryAddClusterConfig(new() { ClusterId = "children", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = backend.Urls.Single() } } })).Success, "Child cluster failed.");

            foreach (var id in new[] { "one", "two" })
            {
                Check((await routes.TryAddRouteConfig(new() { RouteId = id, ClusterId = "children", Match = new() { Path = "/" + id, Methods = ["GET"] } })).Success, "Child route failed.");
                var row = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == id);
                await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(new()
                {
                    PluginId = "claims-transform",
                    PluginVersion = "1.0",
                    Scope = PluginBindingScope.Route,
                    ScopeId = id,
                    RouteUid = row.RouteUid,
                    SchemaVersion = 2,
                    ConfigJson = JsonSerializer.Serialize(new { principalRules = new[] { new { action = "Replace", authenticationType = "test", claim = "role", value = id } }, mappings = new[] { new { claim = "role", target = "Header", name = "X-Role" } } })
                });
            }

            await InternalRouteExecutionChecks.WaitReady(fixture);
            var parent = new DefaultHttpContext { RequestServices = fixture.App.Services, User = new(new ClaimsIdentity([new("role", "parent")], "test")) };
            parent.Request.Scheme = "http";
            parent.Request.Host = new("example.test");
            parent.Request.Protocol = "HTTP/1.1";
            var snapshot = fixture.App.Services.GetRequiredService<IGatewaySnapshotPublisher>().Current;
            await using var batch = await fixture.App.Services.GetRequiredService<IInternalRouteExecutor>().PrepareAsync(parent,
                [new(snapshot.RouteUidsById["one"], "/one"), new(snapshot.RouteUidsById["two"], "/two")], 1024, default);
            var results = await Task.WhenAll(batch.ExecuteAsync(0, default), batch.ExecuteAsync(1, default));
            Check(System.Text.Encoding.UTF8.GetString(results[0].Body) == "one" && System.Text.Encoding.UTF8.GetString(results[1].Body) == "two", "Child principals were mixed.");
            Check(parent.User.FindFirst("role")?.Value == "parent", "Child changed parent identity.");
            await backend.StopAsync();
        });
        await run("Principal claims: replacing the policy evaluator cannot bypass transformation", async () =>
        {
            await using var fixture = await RedirectChecks.Fixture.Start(services => services.AddTransient<Microsoft.AspNetCore.Authorization.Policy.IPolicyEvaluator, Microsoft.AspNetCore.Authorization.Policy.PolicyEvaluator>());
            var config = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
            Check((await config.TryAddRouteConfig(new() { RouteId = "guard", Match = new() { Path = "/guard" } })).Success, "Guard route failed.");
            await fixture.Bind("guard", "redirect", """{"target":"/allowed"}""");
            var row = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == "guard");
            await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(new()
            {
                PluginId = "claims-transform",
                PluginVersion = "1.0",
                Scope = PluginBindingScope.Route,
                ScopeId = "guard",
                RouteUid = row.RouteUid,
                SchemaVersion = 2,
                ConfigJson = """{"principalRules":[{"action":"Add","authenticationType":"test","claim":"scope","value":"read"}]}"""
            });
            await InternalRouteExecutionChecks.WaitReady(fixture);
            using var response = await fixture.Client.GetAsync("/guard");
            Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, "Custom evaluator silently bypassed principal rules.");
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } redis)
        {
            return;
        }

        await run("Principal claims: visitor fallback uses transformed claims without changing stored tickets", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-visitor-principal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var options = ExternalLoginChecks.Options(directory);
                options.Namespace = "principal-" + Guid.NewGuid().ToString("N");
                var configuration = new ConfigurationBuilder().AddJsonStream(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
                { Gateway = new { ExternalLogin = options }, Secrets = new { Redis = redis, Client = "test-client-secret" } }))).Build();
                await using var fixture = await RedirectChecks.Fixture.Start(trustedForwarding: true, configure: services =>
                {
                    services.AddWafishExternalLogin(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    services.AddTransient<IClaimsTransformation, HostTransformation>();
                    services.AddAuthorization(o => o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireClaim("mapped", "host").Build());
                });
                var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
                Check((await routes.TryAddRouteConfig(new() { RouteId = "visitor", Match = new() { Hosts = ["site.test"], Path = "/visitor" } })).Success, "Visitor route failed.");
                await fixture.Bind("visitor", "external-login", """{"site":"website","mode":"page"}""");
                await fixture.Bind("visitor", "redirect", """{"target":"/allowed"}""");
                var row = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == "visitor");
                var binding = new PluginBindingEntity
                {
                    PluginId = "claims-transform",
                    PluginVersion = "1.0",
                    Scope = PluginBindingScope.Route,
                    ScopeId = "visitor",
                    RouteUid = row.RouteUid,
                    SchemaVersion = 2,
                    ConfigJson = """{"principalRules":[{"action":"Add","authenticationType":"Wafish.Visitor.website","claim":"mapped","sourceClaim":"host-added"}]}"""
                };
                await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(binding);
                await InternalRouteExecutionChecks.WaitReady(fixture);
                await using var scope = fixture.App.Services.CreateAsyncScope();
                var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
                context.Request.Scheme = "https";
                context.Request.Host = new("site.test");
                var ticket = ExternalLoginChecks.Ticket();
                await context.SignInAsync(ExternalLoginCatalog.CookieScheme("website"), ticket.Principal, ticket.Properties);
                fixture.Client.DefaultRequestHeaders.Host = "site.test";
                fixture.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
                var cookie = context.Response.Headers.SetCookie.Single()!.Split(';')[0];
                fixture.Client.DefaultRequestHeaders.Add("Cookie", cookie);
                using var response = await fixture.Client.GetAsync("/visitor");
                Check((int)response.StatusCode == 307, "Visitor fallback ran before principal transformation: " + response.StatusCode);
                var cookieOptions = fixture.App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get(ExternalLoginCatalog.CookieScheme("website"));
                var handle = cookieOptions.TicketDataFormat.Unprotect(cookie.Split('=', 2)[1])!;
                var stored = await cookieOptions.SessionStore!.RetrieveAsync(handle.Principal.FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")!.Value);
                Check(!stored!.Principal.HasClaim(c => c.Type is "mapped" or "host-added"), "Visitor transformations changed stored claims.");
                binding.ConfigJson = binding.ConfigJson.Replace("host-added", "missing-source", StringComparison.Ordinal);
                await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(binding);
                await InternalRouteExecutionChecks.WaitReady(fixture);
                using var denied = await fixture.Client.GetAsync("/visitor");
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "Visitor accepted a failed principal rule.");
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>
    /// Coordinates host transformation operations for the test host.
    /// </summary>
    private sealed class HostTransformation : IClaimsTransformation
    {
        /// <inheritdoc/>
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            var clone = new ClaimsPrincipal(principal.Identities.Select(identity => new ClaimsIdentity(identity)));
            if (clone.Identity is ClaimsIdentity identity && !identity.HasClaim(c => c.Type == "host-added"))
            {
                identity.AddClaim(new("host-added", "host"));
            }

            return Task.FromResult(clone);
        }
    }

    /// <summary>
    /// Coordinates authentication pause operations for the test host.
    /// </summary>
    private sealed class AuthenticationPause
    {
        public bool Enabled;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// Coordinates pausing transformation operations for the test host.
    /// </summary>
    /// <param name="pause">The pause included in this pausing transformation.</param>
    private sealed class PausingTransformation(AuthenticationPause pause) : IClaimsTransformation
    {
        /// <inheritdoc/>
        public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (pause.Enabled && principal.Identity?.AuthenticationType == "selected-test")
            {
                pause.Entered.TrySetResult();
                await pause.Release.Task;
            }

            return principal;
        }
    }
}

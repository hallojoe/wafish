using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wafish.Dashboard.Infrastructure.Plugin;
using Wafish.Plugin.Aggregation;
using Wafish.Runtime.InternalExecution;
using Wafish.Services;
using Wafish.Storage;
using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

/// <summary>
/// Verifies aggregation cache behavior in the regression runner.
/// </summary>
internal static class AggregationCacheChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="value">The value used for aggregation cache.</param>
    /// <param name="reason">The reason used for aggregation cache.</param>
    private static void Check(bool value, string reason) => ClaimsTransformChecks.Check(value, reason);

    /// <summary>
    /// Handles options aggregation cache.
    /// </summary>
    private static AggregationOptions Options() => new() { CacheSeconds = 10, Children = [new("one", "one", "/one", ForwardHeaders: ["X-View"])] };

    /// <summary>
    /// Handles context aggregation cache.
    /// </summary>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    /// <param name="query">The query used for aggregation cache.</param>
    /// <param name="user">The user used for aggregation cache.</param>
    private static DefaultHttpContext Context(IServiceProvider services, string query = "", string user = "alice")
    {
        var context = new DefaultHttpContext { RequestServices = services, User = new(new ClaimsIdentity([new("sub", user)], "test")) };
        context.Request.Method = "GET";
        context.Request.Scheme = "https";
        context.Request.Host = new("example.test");
        context.Request.Path = "/combined";
        context.Request.QueryString = new(query);
        context.Response.Body = new MemoryStream();
        return context;
    }

    /// <summary>
    /// Handles body aggregation cache.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    private static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    /// <summary>
    /// Handles the current operation for aggregation cache.
    /// </summary>
    /// <param name="graph">The graph used for aggregation cache.</param>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="options">The optional options for this operation.</param>
    private static Task Invoke(FakeGraph graph, HttpContext context, AggregationOptions? options = null) =>
        new AggregationGraphHandler(graph, new()).InvokeAsync(context, AggregationCompiler.Compile(options ?? Options(), 2));

    /// <summary>
    /// Runs the regression scenarios for aggregation cache.
    /// </summary>
    /// <param name="run">The run used for aggregation cache.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Aggregate cache: safe configuration, identity partitions, expiry, revision changes, and capacity", async () =>
        {
            foreach (var mutate in new Action<AggregationOptions>[] { o => o.CacheSeconds = 0, o => o.CacheSeconds = 301,
                o => o.Stream = true, o => o.AllowPartial = true, o =>
{
o.AllowWrites = true;
o.Children[0] = o.Children[0] with { Method = "POST" };
} })
            {
                var invalid = Options();
                mutate(invalid);

                try
                {
                    AggregationCompiler.Compile(invalid, 2);
                    throw new Exception("Unsafe caching options accepted.");
                }
                catch (ArgumentException)
                {
                }
            }

            try
            {
                AggregationCompiler.Compile(Options());
                throw new Exception("Schema 1 accepted aggregate caching.");
            }
            catch (ArgumentException)
            {
            }

            var clock = new ReviewReleaseChecks.ManualTime();
            await using var services = new ServiceCollection().AddSingleton(new AggregateResponseCache(clock)).BuildServiceProvider();
            var graph = new FakeGraph();
            var first = Context(services);
            await Invoke(graph, first);
            var second = Context(services);
            await Invoke(graph, second);
            Check(graph.Executed == 1 && graph.Replayed == 1 && graph.Prepared == 2 && graph.Disposed == 2 && Body(first) == Body(second), "Cache hit bypassed preparation or fetched upstream data.");
            await Invoke(graph, Context(services, user: "bob"));
            Check(graph.Executed == 2, "Users shared cached data.");
            var header = Context(services);
            header.Request.Headers["X-View"] = "other";
            await Invoke(graph, header);
            Check(graph.Executed == 3, "Forwarded header variants shared data.");
            var cookie = Context(services);
            cookie.Request.Headers.Cookie = "visitor=other";
            await Invoke(graph, cookie);
            Check(graph.Executed == 4, "Visitor cookies shared data.");
            clock.Advance(TimeSpan.FromSeconds(11));
            await Invoke(graph, Context(services));
            Check(graph.Executed == 5, "Expired response was served.");
            graph.Revision++;
            await Invoke(graph, Context(services));
            Check(graph.Executed == 6, "Configuration revisions shared data.");
            var bypass = Context(services);
            bypass.Request.Headers.CacheControl = "no-store";
            await Invoke(graph, bypass);
            Check(graph.Executed == 7, "Request no-store reused cached data.");

            for (var i = 0; i <= AggregateResponseCache.MaxEntries; i++)
                await Invoke(graph, Context(services, "?item=" + i));

            var before = graph.Executed;
            await Invoke(graph, Context(services, "?item=0"));
            Check(graph.Executed == before + 1, "Entry capacity did not evict the oldest response.");
        });
        await run("Aggregate cache: claim provenance, route values, credentials, and identity bounds partition safely", async () =>
        {
            await using var services = new ServiceCollection().AddSingleton(new AggregateResponseCache(TimeProvider.System)).BuildServiceProvider();
            var graph = new FakeGraph();

            DefaultHttpContext Provenance(string issuer)
            {
                var context = Context(services);
                context.Request.RouteValues["customer"] = "42";
                context.Request.Headers.Authorization = new Microsoft.Extensions.Primitives.StringValues(["first", "second"]);
                var claim = new Claim("scope", "read", ClaimValueTypes.String, issuer);
                claim.Properties["source"] = "verified";
                var identity = context.User.Identities.Single();
                identity.AddClaim(claim);
                identity.Label = "visitor";
                identity.BootstrapContext = "bootstrap";
                return context;
            }
            await Invoke(graph, Provenance("issuer-one"));
            await Invoke(graph, Provenance("issuer-one"));
            Check(graph.Executed == 1 && graph.Replayed == 1, "Stable claim provenance did not reuse its entry.");
            await Invoke(graph, Provenance("issuer-two"));
            Check(graph.Executed == 2, "Different claim issuers shared data.");

            foreach (var mutate in new Action<DefaultHttpContext>[] {
                c => c.Request.QueryString = new("?large=" + new string('x', 32769)),
                c => { for (var i = 0; i < 65; i++)
c.Request.RouteValues["r" + i] = i; },
                c => { for (var i = 0; i < 17; i++)
c.User.AddIdentity(new ClaimsIdentity([], "extra")); },
                c => c.User.Identities.First().Actor = new ClaimsIdentity([], "actor"),
                c => c.User.Identities.First().BootstrapContext = new object(),
                c => c.User.Identities.First().Label = new string('x', 32769),
                c => { for (var i = 0; i < 513; i++)
c.User.Identities.First().AddClaim(new("claim", "value")); },
                c =>
{
var claim = c.User.Claims.First();
for (var i = 0; i < 65; i++)
claim.Properties["p" + i] = "v";
},
                c => c.User.Claims.First().Properties["large"] = new string('x', 32769),
                c =>
{
c.User.Identities.First().AddClaim(new("first", new string('x', 32700)));
c.User.Identities.First().AddClaim(new("second", new string('x', 32700)));
},
                c => c.Request.Headers["X-View"] = new string('x', 32769)
            })
            {
                var before = graph.Executed;

                for (var i = 0; i < 2; i++)
                {
                    var context = Context(services);
                    mutate(context);
                    await Invoke(graph, context);
                    Check(context.Response.StatusCode == 200, "Bounded identity bypass prevented a normal read.");
                }

                Check(graph.Executed == before + 2, "Unsupported or oversized cache input was retained.");
            }

            graph.CacheLifetime = TimeSpan.Zero;
            await Invoke(graph, Context(services, "?expired"));
            var count = graph.Executed;
            await Invoke(graph, Context(services, "?expired"));
            Check(graph.Executed == count + 1, "Already-expired response entered the cache.");
        });
        await run("Aggregate cache: byte budgets and missing replay capabilities fail safely", async () =>
        {
            await using var services = new ServiceCollection().AddSingleton(new AggregateResponseCache(TimeProvider.System)).BuildServiceProvider();
            var graph = new FakeGraph { Payload = Encoding.UTF8.GetBytes("\"" + new string('a', 3 * 1024 * 1024) + "\"") };
            var options = Options();
            options.MaxChildBytes = 4 * 1024 * 1024;

            for (var i = 0; i < 6; i++)
                await Invoke(graph, Context(services, "?large=" + i), options);

            var before = graph.Executed;
            await Invoke(graph, Context(services, "?large=0"), options);
            Check(graph.Executed == before + 1, "Byte budget retained more than its bounded capacity.");
            var context = Context(services);
            await new AggregationGraphHandler(new NoReplay(), new()).InvokeAsync(context, AggregationCompiler.Compile(Options(), 2));
            Check(context.Response.StatusCode == 503 && Body(context).Length == 0, "Missing replay capability bypassed checks.");
        });
        await run("Aggregate cache: live policy denial and changed child identities cannot return stored data", async () =>
        {
            await using var services = new ServiceCollection().AddSingleton(new AggregateResponseCache(TimeProvider.System)).BuildServiceProvider();
            var graph = new FakeGraph();
            await Invoke(graph, Context(services));
            graph.Identity = "changed";
            var changed = Context(services);
            await Invoke(graph, changed);
            Check(changed.Response.StatusCode == 503 && Body(changed).Length == 0, "Changed child identity reused cached results.");
            var fresh = Context(services);
            await Invoke(graph, fresh);
            Check(graph.Executed == 2 && fresh.Response.StatusCode == 200, "Identity change did not evict stale data.");
            graph.Deny = true;
            var denied = Context(services);
            await Invoke(graph, denied);
            Check(denied.Response.StatusCode == 403 && Body(denied).Length == 0 && graph.Executed == 2, "Cached data bypassed live authorization.");
            graph.Deny = false;
            await Invoke(graph, Context(services));
            graph.ReplayStatus = 429;
            var limited = Context(services);
            await Invoke(graph, limited);
            Check(limited.Response.StatusCode == 429 && Body(limited).Length == 0, "Cache bypassed child quotas.");
            graph.ReplayStatus = 200;
            graph.CacheLifetime = null;
            await Invoke(graph, Context(services));
            var before = graph.Executed;
            await Invoke(graph, Context(services));
            Check(graph.Executed == before + 1, "Unknown upstream cache policy was stored.");
            var tooLarge = Context(services);
            tooLarge.User.AddIdentity(new ClaimsIdentity([new("large", new string('x', 65537))], "extra"));
            await Invoke(graph, tooLarge);
            Check(tooLarge.Response.StatusCode == 200, "Uncacheable identity could not execute normally.");
        });
        await run("Aggregate cache: upstream freshness and isolated authentication digests preserve privacy", () =>
        {
            var now = DateTimeOffset.UtcNow;
            IHeaderDictionary headers = new HeaderDictionary();
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == TimeSpan.FromMinutes(5), "Default cache lifetime changed.");

            foreach (var control in new[] { "no-store", "no-cache", "private", "max-age=0", "invalid=\"", "public, unknown=1" })
            {
                headers.CacheControl = control;
                Check(InternalResponseCachePolicy.Lifetime(headers, now) == null, "Unsafe cache directive accepted: " + control);
            }

            headers.Clear();
            headers.CacheControl = "public, max-age=10";
            headers.Age = "3";
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == TimeSpan.FromSeconds(7), "Age did not reduce freshness.");
            headers.Age = "invalid";
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == null, "Invalid age accepted.");
            headers.Clear();
            headers.Expires = now.AddMinutes(-1).ToString("r");
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == null, "Expired response accepted.");
            headers.Clear();
            headers.Date = now.AddMinutes(-10).ToString("r");
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == null, "Apparent age ignored.");

            foreach (var name in new[] { "Set-Cookie", "Vary", "Pragma" })
            {
                headers.Clear();
                headers[name] = "value";
                Check(InternalResponseCachePolicy.Lifetime(headers, now) == null, "Sensitive or variant response stored.");
            }

            var context = new DefaultHttpContext { User = new(new ClaimsIdentity([new("sub", "alice")], "test")) };
            var key = InternalResponseCachePolicy.Identity(context);
            Check(key?.Length == 64 && !key.Contains("alice"), "Identity digest exposed claims.");
            context.User.Identities.Single().AddClaim(new("role", "reader"));
            Check(InternalResponseCachePolicy.Identity(context) != key, "Identity digest ignored changed roles.");
            context.Request.Headers.Authorization = "Bearer secret";
            var credential = InternalResponseCachePolicy.Identity(context);
            Check(credential?.Length == 64 && !credential.Contains("secret"), "Identity digest exposed credentials.");
            context.User.Identities.Single().AddClaim(new("large", new string('x', 65537)));
            Check(InternalResponseCachePolicy.Identity(context) == null, "Identity hashing was unbounded.");

            foreach (var mutate in new Action<DefaultHttpContext>[] {
                c => { for (var i = 0; i < 17; i++)
c.User.AddIdentity(new ClaimsIdentity([], "extra")); },
                c => c.User.Identities.First().Actor = new ClaimsIdentity([], "actor"),
                c => c.User.Identities.First().BootstrapContext = new object(),
                c => c.User.Identities.First().Label = new string('x', 32769),
                c => { for (var i = 0; i < 513; i++)
c.User.Identities.First().AddClaim(new("claim", "value")); },
                c => c.User.Claims.First().Properties["large"] = new string('x', 32769),
                c => { for (var i = 0; i < 129; i++)
c.Request.Headers["h" + i] = "value"; },
                c => c.Request.Headers["values"] = new Microsoft.Extensions.Primitives.StringValues(Enumerable.Repeat("value", 129).ToArray()),
                c => c.Request.Headers["large"] = new string('x', 32769)
            })
            {
                var invalid = new DefaultHttpContext { User = new(new ClaimsIdentity([new("sub", "alice")], "test")) };
                mutate(invalid);
                Check(InternalResponseCachePolicy.Identity(invalid) == null, "Prepared identity exceeded its digest limits.");
            }

            var detailed = new DefaultHttpContext { User = new(new ClaimsIdentity([new("sub", "alice")], "test")) };
            detailed.User.Claims.First().Properties["source"] = "verified";
            detailed.User.Identities.Single().BootstrapContext = "bootstrap";
            Check(InternalResponseCachePolicy.Identity(detailed)?.Length == 64, "Bounded claim properties were not included.");
            headers.Clear();
            headers.CacheControl = "public, max-age=600, s-maxage=60";
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == TimeSpan.FromSeconds(60), "Shared freshness did not take precedence.");
            headers.CacheControl = "public, max-age=600";
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == TimeSpan.FromMinutes(5), "Upstream freshness exceeded the maximum.");
            headers.Expires = "invalid";
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == null, "Invalid expiry accepted.");
            headers.Clear();
            headers.Date = "invalid";
            Check(InternalResponseCachePolicy.Lifetime(headers, now) == null, "Invalid response date accepted.");
            return Task.CompletedTask;
        });
        await run("Aggregate cache: real hits enforce native authorization and quotas without forwarding", async () =>
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var backend = builder.Build();
            var calls = 0;
            backend.MapGet("/{**path}", (HttpContext c) =>
{
    Interlocked.Increment(ref calls);
    return Results.Json(new { user = c.Request.Headers["X-User"].ToString() });
});
            await backend.StartAsync();
            var allowed = true;
            await using var fixture = await RedirectChecks.Fixture.Start(services =>
            {
                services.AddAuthentication("cache-test").AddScheme<AuthenticationSchemeOptions, ClaimsTransformChecks.TestAuthentication>("cache-test", _ => { });
                services.AddAuthorization(options => options.AddPolicy("cache-live", policy => policy.AddAuthenticationSchemes("cache-test").RequireAuthenticatedUser().RequireAssertion(_ => allowed)));
                services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddFixedWindowLimiter("cache-one", limiter =>
    {
        limiter.PermitLimit = 1;
        limiter.Window = TimeSpan.FromHours(1);
        limiter.QueueLimit = 0;
    });
});
            });
            var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
            Check((await routes.TryAddClusterConfig(new() { ClusterId = "cache", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = backend.Urls.Single() } } })).Success, "Cache cluster failed.");

            foreach (var id in new[] { "data", "limited", "combined", "limited-cache" })
            {
                Check((await routes.TryAddRouteConfig(new()
                {
                    RouteId = id,
                    ClusterId = id is "data" or "limited" ? "cache" : null,
                    Match = new() { Path = "/" + id, Methods = ["GET"] },
                    AuthorizationPolicy = id is "data" or "limited" ? "cache-live" : null,
                    RateLimiterPolicy = id == "limited" ? "cache-one" : null
                })).Success, "Cache route failed.");
            }

            await fixture.Bind("data", "claims-transform", "{\"mappings\":[{\"claim\":\"sub\",\"target\":\"Header\",\"name\":\"X-User\"}]}");
            var snapshot = fixture.App.Services.GetRequiredService<IGatewaySnapshotPublisher>();

            foreach (var (parent, child) in new[] { ("combined", "data"), ("limited-cache", "limited") })
            {
                var row = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == parent);
                var options = new AggregationOptions { CacheSeconds = 60, Children = [new("data", snapshot.Current.RouteUidsById[child], "/" + child, ForwardHeaders: ["X-Test-Identity"])] };
                await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(new()
                {
                    PluginId = "request-aggregation",
                    PluginVersion = "1.0",
                    Scope = PluginBindingScope.Route,
                    ScopeId = parent,
                    RouteUid = row.RouteUid,
                    SchemaVersion = 2,
                    ConfigJson = JsonSerializer.Serialize(options, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                });
            }

            await InternalRouteExecutionChecks.WaitReady(fixture);

            async Task<HttpResponseMessage> Get(string path, string user = "alice")
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                request.Headers.Add("X-Test-Identity", user);
                return await fixture.Client.SendAsync(request);
            }
            using var first = await Get("/combined");
            var body = await first.Content.ReadAsStringAsync();
            using var hit = await Get("/combined");
            var hitBody = await hit.Content.ReadAsStringAsync();
            Check(first.StatusCode == HttpStatusCode.OK && hit.StatusCode == HttpStatusCode.OK && calls == 1 && body == hitBody && body.Contains("alice"), "Real cache hit forwarded or changed results: " + (int)hit.StatusCode + " " + hitBody);
            Check(hit.Headers.CacheControl?.NoStore == true, "Protected aggregate response became browser-cacheable.");
            using var other = await Get("/combined", "bob");
            Check((await other.Content.ReadAsStringAsync()).Contains("bob") && calls == 2, "Authentication variants shared data.");
            allowed = false;
            using var denial = await Get("/combined");
            Check(denial.StatusCode == HttpStatusCode.Forbidden && calls == 2 && (await denial.Content.ReadAsStringAsync()).Length == 0, "Cached data bypassed changed authorization.");
            allowed = true;
            using var refreshed = await Get("/combined");
            Check(refreshed.StatusCode == HttpStatusCode.OK && calls == 3, "Denied entry was not evicted.");
            using var quotaFirst = await Get("/limited-cache");
            using var quotaHit = await Get("/limited-cache");
            Check(quotaFirst.StatusCode == HttpStatusCode.OK && (int)quotaHit.StatusCode == 429 && calls == 4, "Cache hit bypassed native child quota.");

            try
            {
                await fixture.Bind("data", "response-cache", "{}");
                throw new Exception("Nested child cache accepted.");
            }
            catch (ArgumentException)
            {
            }

            await backend.StopAsync();
        });
    }

    /// <summary>
    /// Coordinates fake graph operations for the test host.
    /// </summary>
    private sealed class FakeGraph : IInternalRouteGraphExecutor, IInternalRouteGraph, IInternalRouteCacheReplay
    {
        public int Executed, Prepared, Replayed, Disposed;
        public bool Deny;
        public int ReplayStatus = 200;
        public long Revision = 1;
        public string Identity = "identity";
        public TimeSpan? CacheLifetime = TimeSpan.FromSeconds(60);
        public byte[] Payload = "{\"ok\":true}"u8.ToArray();
        public long SnapshotVersion => Revision;

        /// <summary>
        /// Prepares graph for the next stage.
        /// </summary>
        /// <param name="context">The HTTP context that carries the request and response.</param>
        /// <param name="routes">The routes used for fake graph.</param>
        /// <param name="limit">The maximum value the operation allows.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task<IInternalRouteGraph> PrepareGraphAsync(HttpContext context, IReadOnlyList<string> routes, int limit, CancellationToken token) => Task.FromResult<IInternalRouteGraph>(this);

        /// <summary>
        /// Prepares child for the next stage.
        /// </summary>
        /// <param name="index">The index used for fake graph.</param>
        /// <param name="request">The request used for fake graph.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task PrepareChildAsync(int index, InternalRouteRequest request, CancellationToken token)
        {
            Prepared++;
            if (Deny)
            {
                throw new InternalRouteException(403, "child_authorization");
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Runs the pending fake graph work and reports the result.
        /// </summary>
        /// <param name="index">The index used for fake graph.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken token)
        {
            Executed++;
            return Task.FromResult(new InternalRouteResponse(200, "application/json", null, null, Payload) { CacheLifetime = CacheLifetime, CacheIdentity = Identity });
        }

        /// <summary>
        /// Reuses the recorded result for fake graph.
        /// </summary>
        /// <param name="index">The index used for fake graph.</param>
        /// <param name="response">The response used for fake graph.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task<InternalRouteResponse> ReplayAsync(int index, InternalRouteResponse response, CancellationToken token)
        {
            Replayed++;
            return Task.FromResult(response with { StatusCode = ReplayStatus, CacheIdentity = Identity });
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync()
        {
            Disposed++;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Coordinates no replay operations for the test host.
    /// </summary>
    private sealed class NoReplay : IInternalRouteGraphExecutor, IInternalRouteGraph
    {
        public long SnapshotVersion => 1;

        /// <summary>
        /// Prepares graph for the next stage.
        /// </summary>
        /// <param name="context">The HTTP context that carries the request and response.</param>
        /// <param name="routes">The routes used for no replay.</param>
        /// <param name="limit">The maximum value the operation allows.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task<IInternalRouteGraph> PrepareGraphAsync(HttpContext context, IReadOnlyList<string> routes, int limit, CancellationToken token) => Task.FromResult<IInternalRouteGraph>(this);

        /// <summary>
        /// Prepares child for the next stage.
        /// </summary>
        /// <param name="index">The index used for no replay.</param>
        /// <param name="request">The request used for no replay.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task PrepareChildAsync(int index, InternalRouteRequest request, CancellationToken token) => throw new Exception("Unexpected preparation.");

        /// <summary>
        /// Runs the pending no replay work and reports the result.
        /// </summary>
        /// <param name="index">The index used for no replay.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken token) => throw new Exception("Unexpected execution.");

        /// <inheritdoc/>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

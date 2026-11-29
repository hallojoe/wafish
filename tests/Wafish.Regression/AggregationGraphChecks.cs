using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wafish.Dashboard.Infrastructure.Plugin;
using Wafish.Plugin.Aggregation;
using Wafish.Services;
using Wafish.Storage;
using Wafish.Storage.Entities;
using Yarp.ReverseProxy.Configuration;

/// <summary>
/// Verifies aggregation graph behavior in the regression runner.
/// </summary>
internal static class AggregationGraphChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="value">The value used for aggregation graph.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool value, string message) => ClaimsTransformChecks.Check(value, message);

    /// <summary>
    /// Handles options aggregation graph.
    /// </summary>
    private static AggregationOptions Options() => new()
    {
        Children = [new("lookup", "lookup-uid", "/lookup"), new("orders", "orders-uid", "/orders/{result.id}", [new("filter", "{result.filter}")])
        { Inputs = [new("id", "lookup", "/id"), new("filter", "lookup", "/filter")] }]
    };

    /// <summary>
    /// Handles context aggregation graph.
    /// </summary>
    /// <param name="services">The service provider used to resolve dependencies.</param>
    private static DefaultHttpContext Context(IServiceProvider? services = null)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        if (services != null)
        {
            context.RequestServices = services;
        }

        return context;
    }

    /// <summary>
    /// Handles body aggregation graph.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    private static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    /// <summary>
    /// Handles JSON aggregation graph.
    /// </summary>
    /// <param name="json">The JSON used for aggregation graph.</param>
    /// <param name="status">The status used for aggregation graph.</param>
    private static InternalRouteResponse Json(string json, int status = 200) => new(status, "application/json", null, null, Encoding.UTF8.GetBytes(json));

    /// <summary>
    /// Runs the regression scenarios for aggregation graph.
    /// </summary>
    /// <param name="run">The run used for aggregation graph.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Aggregate graphs: immutable DAGs, pointers, dependency bounds, and schema 1 compatibility", () =>
        {
            var options = Options();
            var plan = AggregationCompiler.Compile(options, 2);
            Check(plan.Graph!.Levels.Length == 2 && plan.Graph.Nodes[1].Dependencies.SequenceEqual([0]), "Dependency graph was not compiled.");
            options.Children[1].Inputs![0] = new("changed", "lookup", "/other");
            Check(plan.Graph.Nodes[1].Inputs[0].Name == "id", "Graph inputs remained mutable.");

            foreach (var mutate in new Action<AggregationOptions>[] {
                o => o.Children[0] = o.Children[0] with { DependsOn = ["orders"] },
                o => o.Children[0] = o.Children[0] with { DependsOn = ["missing"] },
                o => o.Children[1] = o.Children[1] with { Inputs = [new("id", "lookup", "bad"), new("filter", "lookup", "/filter")] },
                o => o.Children[1] = o.Children[1] with { Inputs = [new("id", "lookup", "/~2"), new("filter", "lookup", "/filter")] },
                o => o.Children[1] = o.Children[1] with { Path = "/{result.missing}" },
                o => o.Composition = new() { ["value"] = new("missing") },
                o =>
{
o.Composition = new() { ["value"] = new("lookup") };
o.Composer = "custom";
}
            })
            {
                var invalid = Options();
                mutate(invalid);

                try
                {
                    AggregationCompiler.Compile(invalid, 2);
                    throw new Exception("Invalid graph accepted.");
                }
                catch (ArgumentException)
                {
                }
            }

            try
            {
                AggregationCompiler.Compile(Options());
                throw new Exception("Schema 1 accepted dependencies.");
            }
            catch (ArgumentException)
            {
            }

            var legacy = JsonSerializer.Serialize(new AggregationOptions { Children = [new("one", "uid", "/one")] }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Check(!legacy.Contains("inputs") && !legacy.Contains("allowPartial") && !legacy.Contains("composition"), "Schema 1 JSON acquired schema 2 fields.");
            return Task.CompletedTask;
        });
        await run("Aggregate graphs: dependent inputs, explicit partial results, and bounded composition", async () =>
        {
            var options = Options();
            options.Composition = new() { ["answer"] = new("orders", "/items/0"), ["source"] = new("lookup", "/a~1b/~0key") };
            var executor = new FakeGraph((index, _) => Task.FromResult(index == 0 ? Json("""{"id":42,"filter":"a&b={query.inject}","a/b":{"~key":"source"}}""") : Json("""{"items":[{"ok":true}]}""")));
            var context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(context.Response.StatusCode == 200 && executor.Disposed && executor.Calls[1]!.Path == "/orders/42", "Dependent execution failed.");
            Check(executor.Calls[1]!.QueryString == "?filter=a%26b%3D%7Bquery.inject%7D", "Result values injected another template or query.");
            Check(Body(context) == """{"answer":{"ok":true},"source":"source"}""", "JSON Pointer composition failed.");
            options = Options();
            options.AllowPartial = true;
            options.Children[1] = options.Children[1] with { Optional = true };
            executor = new((index, _) => Task.FromResult(index == 0 ? Json("""{"id":42,"filter":"ok"}""") : Json("private-error-body", 500)));
            context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(context.Response.StatusCode == 200 && Body(context).Contains("\"complete\":false") && Body(context).Contains("child_response") && !Body(context).Contains("private-error"), "Partial response leaked backend errors.");

            foreach (var status in new[] { 401, 403, 429 })
            {
                executor = new((index, _) => Task.FromResult(index == 0 ? Json("""{"id":42,"filter":"ok"}""") : Json("secret", status)));
                context = Context();
                await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
                Check(context.Response.StatusCode == status && Body(context).Length == 0 && executor.Disposed, "Partial mode bypassed child policy.");
            }

            foreach (var source in new[] { "{}", "{\"id\":\"../bad\",\"filter\":\"ok\"}", "{\"id\":{},\"filter\":\"ok\"}" })
            {
                executor = new((_, _) => Task.FromResult(Json(source)));
                context = Context();
                await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(Options(), 2));
                Check(context.Response.StatusCode == 502 && executor.Executed == 1 && Body(context).Length == 0, "Invalid dependent input reached child.");
            }

            executor = new((_, _) => Task.FromResult(Json("{\"large\":\"value\"}")));
            context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(Options(), 2) with { MaxCombinedBytes = 1 });
            Check(context.Response.StatusCode == 502 && executor.Disposed, "Combined response budget bypassed.");
            await using var services = new ServiceCollection().AddSingleton<IAggregateComposer, CountComposer>().BuildServiceProvider();
            options = new() { Children = [new("one", "one", "/one")], Composer = "count" };
            executor = new((_, _) => Task.FromResult(Json("{}")));
            context = Context(services);
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(Body(context) == "{\"count\":1}", "Registered composer was not invoked.");
        });
        await run("Aggregate graphs: real routes retain one generation through dependent execution", async () =>
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var backend = builder.Build();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            backend.MapGet("/lookup", async () =>
{
    entered.TrySetResult();
    await release.Task;
    return Results.Json(new { id = 42, filter = "active" });
});
            backend.MapGet("/orders/{id}", (HttpContext c) => Results.Json(new { id = c.Request.RouteValues["id"], marker = c.Request.Headers["X-Marker"].ToString() }));
            await backend.StartAsync();
            await using var fixture = await RedirectChecks.Fixture.Start();
            var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
            Check((await routes.TryAddClusterConfig(new() { ClusterId = "graph", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = backend.Urls.Single() } } })).Success, "Graph cluster failed.");

            foreach (var (id, path) in new[] { ("lookup", "/lookup"), ("orders", "/orders/{id}"), ("graph", "/graph") })
            {
                Check((await routes.TryAddRouteConfig(new()
                {
                    RouteId = id,
                    ClusterId = id == "graph" ? null : "graph",
                    Match = new() { Path = path, Methods = ["GET"] },
                    Transforms = id == "orders" ? [new Dictionary<string, string> { ["RequestHeader"] = "X-Marker", ["Set"] = "old" }] : null
                })).Success, "Graph route failed.");
            }

            var snapshot = fixture.App.Services.GetRequiredService<IGatewaySnapshotPublisher>();
            var options = Options();
            options.Children[0] = options.Children[0] with { RouteUid = snapshot.Current.RouteUidsById["lookup"] };
            options.Children[1] = options.Children[1] with { RouteUid = snapshot.Current.RouteUidsById["orders"] };
            var row = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == "graph");
            await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(new()
            {
                PluginId = "request-aggregation",
                PluginVersion = "1.0",
                Scope = PluginBindingScope.Route,
                ScopeId = "graph",
                RouteUid = row.RouteUid,
                SchemaVersion = 2,
                ConfigJson = JsonSerializer.Serialize(options, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
            await InternalRouteExecutionChecks.WaitReady(fixture);
            var pending = fixture.Client.GetAsync("/graph");

            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var old = snapshot.Current.Routes.Single(r => r.RouteId == "orders");
                Check((await routes.TryAddRouteConfig(old with { Transforms = [new Dictionary<string, string> { ["RequestHeader"] = "X-Marker", ["Set"] = "new" }] })).Success, "Graph child update failed.");
            }
            finally
            {
                release.TrySetResult();
            }

            using var response = await pending;
            var body = await response.Content.ReadAsStringAsync();
            Check(response.StatusCode == HttpStatusCode.OK && body.Contains("\"marker\":\"old\"") && body.Contains("\"id\":\"42\""), "Dependency mixed routing revisions: " + body);
            await InternalRouteExecutionChecks.WaitReady(fixture);
            var graphExecutor = fixture.App.Services.GetRequiredService<IInternalRouteGraphExecutor>();
            var parent = Context(fixture.App.Services);
            parent.Request.Scheme = "http";
            parent.Request.Host = new("example.test");
            await using (var graph = await graphExecutor.PrepareGraphAsync(parent, [snapshot.Current.RouteUidsById["orders"]], 1024, default))
            {
                var call = new InternalRouteCall(snapshot.Current.RouteUidsById["orders"], "/orders/42");

                foreach (var request in new[] { new InternalRouteRequest(call with { RouteUid = "wrong" }), new InternalRouteRequest(call) { Method = "POST" },
                    new InternalRouteRequest(call with { Path = "//invalid" }), new InternalRouteRequest(call with { QueryString = "invalid" }),
                    new InternalRouteRequest(call with { ForwardHeaders = ["bad\r\nheader"] }) })
                {
                    try
                    {
                        await graph.PrepareChildAsync(0, request, default);
                        throw new Exception("Invalid graph request accepted.");
                    }
                    catch (InternalRouteException error)
                    {
                        Check(error.StatusCode == 400, "Wrong graph validation status.");
                    }
                }

                try
                {
                    await graph.ExecuteAsync(0, default);
                    throw new Exception("Unprepared child executed.");
                }
                catch (InvalidOperationException)
                {
                }

                await graph.PrepareChildAsync(0, new(call), default);

                try
                {
                    await graph.PrepareChildAsync(0, new(call), default);
                    throw new Exception("Duplicate preparation accepted.");
                }
                catch (InvalidOperationException)
                {
                }

                Check((await graph.ExecuteAsync(0, default)).StatusCode == 200, "Prepared child failed.");

                try
                {
                    await graph.ExecuteAsync(0, default);
                    throw new Exception("Child executed twice.");
                }
                catch (InvalidOperationException)
                {
                }
            }
            await backend.StopAsync();
        });
        await run("Aggregate graphs: cancellation, skipped dependants, preflight, and output bounds", async () =>
        {
            var options = Options();
            options.AllowPartial = true;
            options.Children[0] = options.Children[0] with { Optional = true };
            options.Children[1] = options.Children[1] with { Optional = true };
            var executor = new FakeGraph((_, _) => Task.FromResult(Json("sensitive", 500)));
            var context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(executor.Executed == 1 && Body(context).Contains("dependency_failed") && !Body(context).Contains("sensitive"), "Failed dependency did not skip its child.");
            options = new() { Children = [new("one", "one", "/one") { Optional = true }], AllowPartial = true };
            executor = new((_, _) => throw new InternalRouteException(502, "sensitive-error-detail"));
            context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(!Body(context).Contains("sensitive-error-detail") && Body(context).Contains("child_response"), "Internal exception detail escaped into partial response.");
            executor = new((_, _) => Task.FromResult(Json("{}"))) { DenyPreparation = true };
            context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(context.Response.StatusCode == 403 && executor.Executed == 0 && executor.Disposed, "Preflight denial dispatched a child.");

            foreach (var response in new[] { Json("not-json"), Json("{}") with { ContentType = "text/plain" },
                Json("{}") with { ContentEncoding = "gzip" } })
            {
                executor = new((_, _) => Task.FromResult(response));
                context = Context();
                await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
                Check(context.Response.StatusCode == 200 && Body(context).Contains("\"complete\":false") && !Body(context).Contains("not-json"), "Invalid child data escaped validation.");
            }

            options.AllowPartial = false;
            executor = new((_, _) => Task.FromResult(new InternalRouteResponse(204, null, null, null, [])));
            context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(Body(context) == "{\"one\":null}", "No-content result did not compose as null.");
            executor = new((_, _) => Task.FromResult(Json("{}")));
            context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2) with { MaxCombinedBytes = 4 });
            Check(context.Response.StatusCode == 502 && Body(context).Length == 0, "Composition framing exceeded output bounds.");
            context = Context();
            context.Request.ContentLength = 1;
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(context.Response.StatusCode == 400, "Read aggregation accepted a request body.");
            var admission = new AggregationAdmission();
            using var occupied = admission.TryAcquire(AggregationAdmission.MaxBufferBytes);
            context = Context();
            await new AggregationGraphHandler(executor, admission).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
            Check(context.Response.StatusCode == 503, "Graph bypassed shared admission.");
            var joined = false;
            executor = new(async (_, cancellation) =>
{
    try
    {
        await Task.Delay(Timeout.Infinite, cancellation);
    }
    finally
    {
        joined = true;
    }

    return Json("{}");
});
            context = Context();
            await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2) with { TimeoutSeconds = 1 });
            Check(context.Response.StatusCode == 504 && joined && executor.Disposed, "Deadline did not cancel and join graph work.");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            context = Context();
            context.RequestAborted = cancelled.Token;

            try
            {
                await new AggregationGraphHandler(executor, new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));
                throw new Exception("Client cancellation ignored.");
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    /// <summary>
    /// Coordinates count composer operations for the test host.
    /// </summary>
    private sealed class CountComposer : IAggregateComposer
    {
        public string Name => "count";

        /// <inheritdoc/>
        public ValueTask<JsonElement> ComposeAsync(IReadOnlyDictionary<string, JsonElement> results, CancellationToken cancellationToken) =>
            ValueTask.FromResult(JsonSerializer.SerializeToElement(new { count = results.Count }));
    }

    /// <summary>
    /// Coordinates fake graph operations for the test host.
    /// </summary>
    /// <param name="response">The response included in this fake graph.</param>
    private sealed class FakeGraph(Func<int, CancellationToken, Task<InternalRouteResponse>> response) : IInternalRouteGraphExecutor, IInternalRouteGraph
    {
        public InternalRouteCall?[] Calls = [];
        public int Executed;
        public bool Disposed;
        public bool DenyPreparation;
        public long SnapshotVersion => 7;

        /// <inheritdoc/>
        public Task<IInternalRouteGraph> PrepareGraphAsync(HttpContext parent, IReadOnlyList<string> routeUids, int maxResponseBytes, CancellationToken cancellationToken)
        {
            Calls = new InternalRouteCall?[routeUids.Count];
            return Task.FromResult<IInternalRouteGraph>(this);
        }

        /// <inheritdoc/>
        public Task PrepareChildAsync(int index, InternalRouteRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DenyPreparation)
            {
                throw new InternalRouteException(403, "child_authorization");
            }

            Calls[index] = request.Call;
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        public Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken cancellationToken)
        {
            Check(Calls[index] != null, "Child executed without preparation.");
            Interlocked.Increment(ref Executed);
            return response(index, cancellationToken);
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

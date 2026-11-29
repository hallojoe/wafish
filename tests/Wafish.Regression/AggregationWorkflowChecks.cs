using System.Net;
using System.Text;
using System.Text.Json;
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
/// Verifies aggregation workflow behavior in the regression runner.
/// </summary>
internal static class AggregationWorkflowChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="value">The value used for aggregation workflow.</param>
    /// <param name="reason">The reason used for aggregation workflow.</param>
    private static void Check(bool value, string reason) => ClaimsTransformChecks.Check(value, reason);

    /// <summary>
    /// Handles options aggregation workflow.
    /// </summary>
    private static AggregationOptions Options() => new()
    {
        AllowWrites = true,
        Children = [new("first", "first", "/first") { Method = "POST", Body = new("parent", "/ticket") },
            new("second", "second", "/second/{result.id}") { Method = "PUT", Inputs = [new("id", "first", "/id")], Body = new("result", "", "first") }]
    };

    /// <summary>
    /// Handles context aggregation workflow.
    /// </summary>
    /// <param name="body">The body used for aggregation workflow.</param>
    /// <param name="method">The method used for aggregation workflow.</param>
    private static DefaultHttpContext Context(string? body = "{\"ticket\":{\"subject\":\"Help\"}}", string method = "POST")
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Request.Method = method;
        if (body != null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
            context.Request.ContentType = "application/json";
        }

        return context;
    }

    /// <summary>
    /// Handles body aggregation workflow.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    private static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    /// <summary>
    /// Handles JSON aggregation workflow.
    /// </summary>
    /// <param name="text">The input text to inspect or convert.</param>
    /// <param name="status">The status used for aggregation workflow.</param>
    private static InternalRouteResponse Json(string text, int status = 200) => new(status, "application/json", null, null, Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// Runs the regression scenarios for aggregation workflow.
    /// </summary>
    /// <param name="graph">The graph used for aggregation workflow.</param>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="options">The options used for aggregation workflow.</param>
    /// <param name="admission">The optional admission for this operation.</param>
    private static async Task Run(FakeGraph graph, HttpContext context, AggregationOptions options, AggregationAdmission? admission = null) =>
        await new AggregationGraphHandler(graph, admission ?? new()).InvokeAsync(context, AggregationCompiler.Compile(options, 2));

    /// <summary>
    /// Runs the regression scenarios for aggregation workflow.
    /// </summary>
    /// <param name="run">The run used for aggregation workflow.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Aggregate workflows: opt-in writes, parent verbs, JSON bodies, and schema compatibility", async () =>
        {
            foreach (var mutate in new Action<AggregationOptions>[] {
                o => o.AllowWrites = false,
                o => o.MaxRequestBytes = 1048577,
                o => o.MaxCombinedBytes = 4095,
                o => o.Children[0] = o.Children[0] with { Method = "TRACE" },
                o => o.Children[0] = o.Children[0] with { Body = new("unknown") },
                o => o.Children[0] = o.Children[0] with { Body = new("result", "", "missing") },
                o => o.Children[0] = o.Children[0] with { Body = new("parent", "", "first") },
                o => o.Composer = "custom"
            })
            {
                var invalid = Options();
                mutate(invalid);

                try
                {
                    AggregationCompiler.Compile(invalid, 2);
                    throw new Exception("Invalid workflow accepted.");
                }
                catch (ArgumentException)
                {
                }
            }

            try
            {
                AggregationCompiler.Compile(Options());
                throw new Exception("Schema 1 accepted writes.");
            }
            catch (ArgumentException)
            {
            }

            var options = Options();
            var graph = new FakeGraph((index, _) => Task.FromResult(Json(index == 0 ? "{\"id\":42}" : "{\"saved\":true}")));
            var context = Context();
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 200 && graph.Disposed && graph.Requests.Count == 2, "Write graph failed.");
            Check(graph.Requests[0].Method == "POST" && Encoding.UTF8.GetString(graph.Requests[0].Body.Span) == "{\"subject\":\"Help\"}", "Parent JSON selection failed.");
            Check(graph.Requests[1].Method == "PUT" && graph.Requests[1].Call.Path == "/second/42" && Encoding.UTF8.GetString(graph.Requests[1].Body.Span) == "{\"id\":42}", "Dependent write selection failed.");
            Check(Body(context).Contains("\"complete\":true") && Body(context).Split("completed").Length == 3, "Write completion outcomes missing.");
            context = Context(method: "GET");
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 405, "Safe parent dispatched writes.");

            foreach (var (body, contentType, limit, expected) in new[] {
                ("not JSON", "application/json", 1024, 400), ("{}", "text/plain", 1024, 415),
                ("{\"ticket\":123}", "application/json", 2, 413), ("{}", "application/json", 1024, 400)
            })
            {
                options = Options();
                options.MaxRequestBytes = limit;
                context = Context(body);
                context.Request.ContentType = contentType;
                graph = new((_, _) => Task.FromResult(Json("{}")));
                await Run(graph, context, options);
                Check(context.Response.StatusCode == expected && graph.Executed == 0, "Invalid parent body reached an upstream.");
            }

            options = Options();
            options.Children[0] = options.Children[0] with { Body = null };
            context = Context();
            graph = new((_, _) => Task.FromResult(Json("{}")));
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 400, "Unused parent body was accepted.");
        });
        await run("Aggregate workflows: completed, uncertain, failed, and skipped outcomes never retry writes", async () =>
        {
            var options = Options();
            var graph = new FakeGraph((index, _) => index == 0 ? Task.FromResult(Json("{\"id\":42}")) : throw new IOException("private failure"));
            var context = Context();
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 502 && graph.Executed == 2 && graph.Disposed && Body(context).Contains("uncertain") && Body(context).Contains("completed") && !Body(context).Contains("private failure"), "Uncertain write was hidden or retried.");
            graph = new((_, _) => Task.FromResult(Json("private backend failure", 500)));
            context = Context();
            await Run(graph, context, options);
            Check(graph.Executed == 1 && Body(context).Contains("skipped") && Body(context).Contains("uncertain") && !Body(context).Contains("private backend"), "Failed write executed its dependant.");
            graph = new((_, _) => Task.FromResult(Json("invalid JSON")));
            context = Context();
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 502 && Body(context).Contains("completed") && !Body(context).Contains("invalid JSON"), "Successful write lost its acknowledgement after invalid JSON.");

            foreach (var policy in new[] { 401, 403, 429 })
            {
                graph = new((index, _) => Task.FromResult(index == 0 ? Json("{\"id\":42}") : Json("private", policy)));
                context = Context();
                await Run(graph, context, options);
                using var body = JsonDocument.Parse(Body(context));
                Check(context.Response.StatusCode == policy && body.RootElement.GetProperty("results").EnumerateObject().Count() == 0 && Body(context).Contains("failed"), "Policy failure leaked buffered results.");
            }

            graph = new((_, _) => Task.FromResult(Json("{}"))) { Denied = true };
            context = Context();
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 403 && graph.Executed == 0 && Body(context).Contains("skipped"), "Preflight failure dispatched writes.");
            options.AllowPartial = true;
            options.Children[0] = options.Children[0] with { Optional = true };
            options.Children[1] = options.Children[1] with { Optional = true };
            graph = new((_, _) => Task.FromResult(Json("private", 500)));
            context = Context();
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 200 && graph.Executed == 1 && Body(context).Contains("dependency_failed") && Body(context).Contains("uncertain"), "Optional write failure did not skip its dependant.");
            options = new() { AllowWrites = true, MaxCombinedBytes = 4096, Children = [new("write", "write", "/write") { Method = "POST" }] };
            graph = new((_, _) => Task.FromResult(Json("\"" + new string('a', 4050) + "\"")));
            context = Context(null);
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 502 && Body(context).Length < 4096 && Body(context).Contains("completed"), "Envelope overflow lost its completed write or exceeded its bound.");
            options = Options();
            using var cancellation = new CancellationTokenSource();
            graph = new(async (_, token) =>
{
    cancellation.Cancel();
    await Task.Delay(Timeout.Infinite, token);
    return Json("{}");
});
            context = Context();
            context.RequestAborted = cancellation.Token;

            try
            {
                await Run(graph, context, options);
                throw new Exception("Client cancellation returned a success.");
            }
            catch (OperationCanceledException)
            {
            }

            Check(graph.Disposed && graph.Executed == 1, "Client cancellation leaked graph ownership.");
            options.TimeoutSeconds = 1;
            var joined = false;
            graph = new(async (_, token) =>
{
    try
    {
        await Task.Delay(Timeout.Infinite, token);
    }
    finally
    {
        joined = true;
    }

    return Json("{}");
});
            context = Context();
            await Run(graph, context, options);
            Check(context.Response.StatusCode == 504 && joined && graph.Disposed && Body(context).Contains("uncertain"), "Write timeout lost its outcome or child ownership.");
        });
        await run("Aggregate workflows: NDJSON delivers completed children before final summary and bounds output", async () =>
        {
            var options = new AggregationOptions { Stream = true, Children = [new("one", "one", "/one"), new("two", "two", "/two") { DependsOn = ["one"] }] };
            var context = Context(null, "GET");
            var graph = new FakeGraph((index, _) =>
            {
                if (index == 1)
                {
                    Check(Body(context).Contains("\"type\":\"result\"") && !Body(context).Contains("summary"), "Streaming buffered all child results.");
                }

                return Task.FromResult(index == 0 ? Json("{\"ok\":true}") : Json("sensitive", 500));
            });
            await Run(graph, context, options);
            var lines = Body(context).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Check(lines.Length == 2 && lines[0].Contains("result") && lines[1].Contains("summary") && lines[1].Contains("\"complete\":false") && !Body(context).Contains("sensitive"), "NDJSON terminal failure is missing.");
            graph = new((_, _) => Task.FromResult(Json("{}")));
            context = Context(null, "GET");
            await Run(graph, context, options);
            Check(Body(context).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 3 && Body(context).Contains("\"complete\":true"), "Complete NDJSON framing failed.");
            options.MaxCombinedBytes = 4096;
            graph = new((_, _) => Task.FromResult(Json("{}")));
            context = Context(null, "GET");
            await Run(graph, context, options);
            Check(Encoding.UTF8.GetByteCount(Body(context)) <= 4096 && Body(context).Contains("\"complete\":false"), "Streaming exceeded its total output budget.");
            var admission = new AggregationAdmission();
            using var occupied = admission.TryAcquire(AggregationAdmission.MaxBufferBytes);
            context = Context(null, "GET");
            await Run(graph, context, options, admission);
            Check(context.Response.StatusCode == 503, "Workflow bypassed admission.");
        });
        await run("Aggregate workflows: real internal writes carry bodies and CSRF context with bounded methods", async () =>
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var backend = builder.Build();
            backend.MapPost("/write", async (HttpContext c) =>
            {
                using var input = await JsonDocument.ParseAsync(c.Request.Body);
                return Results.Json(new { received = input.RootElement.GetProperty("subject").GetString(), origin = c.Request.Headers.Origin.ToString(), csrf = c.Request.Headers["X-Wafish-CSRF"].ToString() });
            });
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            backend.MapGet("/first", () => Results.Json(new { ok = true }));
            backend.MapGet("/later", async (HttpContext c) =>
{
    await release.Task.WaitAsync(c.RequestAborted);
    c.Response.StatusCode = 403;
});
            await backend.StartAsync();
            await using var fixture = await RedirectChecks.Fixture.Start();
            var routes = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
            Check((await routes.TryAddClusterConfig(new() { ClusterId = "workflow", Destinations = new Dictionary<string, DestinationConfig> { ["one"] = new() { Address = backend.Urls.Single() } } })).Success, "Workflow cluster failed.");

            foreach (var (id, method) in new[] { ("write", "POST"), ("workflow", "POST"), ("safe", "GET"), ("first", "GET"), ("later", "GET"), ("stream", "GET") })
            {
                Check((await routes.TryAddRouteConfig(new() { RouteId = id, ClusterId = id is "write" or "first" or "later" ? "workflow" : null, Match = new() { Path = "/" + id, Methods = [method] } })).Success, "Workflow route failed.");
            }

            var snapshot = fixture.App.Services.GetRequiredService<IGatewaySnapshotPublisher>();
            var options = new AggregationOptions { AllowWrites = true, Children = [new("write", snapshot.Current.RouteUidsById["write"], "/write") { Method = "POST", Body = new("parent") }] };

            async Task Bind(string route)
            {
                var row = (await fixture.App.Services.GetRequiredService<IRouteRepository>().GetAllRoutesAsync()).Single(r => r.RouteId == route);
                await fixture.App.Services.GetRequiredService<IPluginBindingMutationService>().UpsertAsync(new()
                {
                    PluginId = "request-aggregation",
                    PluginVersion = "1.0",
                    Scope = PluginBindingScope.Route,
                    ScopeId = route,
                    RouteUid = row.RouteUid,
                    SchemaVersion = 2,
                    ConfigJson = JsonSerializer.Serialize(options, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                });
            }
            try
            {
                await Bind("safe");
                throw new Exception("Safe aggregate route accepted write children.");
            }
            catch (ArgumentException)
            {
            }

            await Bind("workflow");
            await InternalRouteExecutionChecks.WaitReady(fixture);

            try
            {
                await fixture.Bind("write", "request-retry", "{}");
                throw new Exception("Write child accepted retries.");
            }
            catch (ArgumentException)
            {
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, "/workflow") { Content = new StringContent("{\"subject\":\"Help\"}", Encoding.UTF8, "application/json") };
            request.Headers.Add("Origin", "https://example.test");
            request.Headers.Add("X-Wafish-CSRF", "proof");
            using var response = await fixture.Client.SendAsync(request);
            var result = await response.Content.ReadAsStringAsync();
            Check(response.StatusCode == HttpStatusCode.OK && result.Contains("Help") && result.Contains("https://example.test") && result.Contains("proof"), "Internal write lost body or CSRF context: " + result);
            options = new()
            {
                Stream = true,
                Children = [new("first", snapshot.Current.RouteUidsById["first"], "/first"),
                new("later", snapshot.Current.RouteUidsById["later"], "/later") { DependsOn = ["first"] }]
            };
            await Bind("stream");
            await InternalRouteExecutionChecks.WaitReady(fixture);

            try
            {
                using var streaming = await fixture.Client.GetAsync("/stream", HttpCompletionOption.ResponseHeadersRead);
                Check(streaming.StatusCode == HttpStatusCode.OK && streaming.Content.Headers.ContentType?.MediaType == "application/x-ndjson", "NDJSON headers missing.");
                using var reader = new StreamReader(await streaming.Content.ReadAsStreamAsync());
                var first = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Check(first?.Contains("\"type\":\"result\"") == true, "First completed result was not flushed.");
                var last = reader.ReadLineAsync();
                Check(!last.IsCompleted, "Final summary preceded its pending dependency.");
                release.TrySetResult();
                var summary = await last.WaitAsync(TimeSpan.FromSeconds(5));
                Check(summary?.Contains("\"status\":403") == true && summary.Contains("\"type\":\"summary\""), "Post-header policy failure lacked a terminal event.");
                Check(await reader.ReadLineAsync() == null, "NDJSON emitted data after its terminal event.");
            }
            finally
            {
                release.TrySetResult();
            }

            await backend.StopAsync();
        });
    }

    /// <summary>
    /// Coordinates fake graph operations for the test host.
    /// </summary>
    /// <param name="execute">The execute included in this fake graph.</param>
    private sealed class FakeGraph(Func<int, CancellationToken, Task<InternalRouteResponse>> execute) : IInternalRouteGraphExecutor, IInternalRouteGraph
    {
        public List<InternalRouteRequest> Requests { get; } = [];
        public int Executed; public bool Disposed; public bool Denied;
        public long SnapshotVersion => 1;

        /// <summary>
        /// Prepares graph for the next stage.
        /// </summary>
        /// <param name="context">The HTTP context that carries the request and response.</param>
        /// <param name="routeUids">The route UIDs used for fake graph.</param>
        /// <param name="maxBytes">The max bytes used for fake graph.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task<IInternalRouteGraph> PrepareGraphAsync(HttpContext context, IReadOnlyList<string> routeUids, int maxBytes, CancellationToken token) => Task.FromResult<IInternalRouteGraph>(this);

        /// <summary>
        /// Prepares child for the next stage.
        /// </summary>
        /// <param name="index">The index used for fake graph.</param>
        /// <param name="request">The request used for fake graph.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task PrepareChildAsync(int index, InternalRouteRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Denied)
            {
                throw new InternalRouteException(403, "child_policy");
            }

            Requests.Add(request);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Runs the pending fake graph work and reports the result.
        /// </summary>
        /// <param name="index">The index used for fake graph.</param>
        /// <param name="token">A token that cancels the operation.</param>
        public Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken token)
        {
            Interlocked.Increment(ref Executed);
            return execute(index, token);
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

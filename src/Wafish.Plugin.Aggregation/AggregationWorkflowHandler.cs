using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Wafish.Services;

namespace Wafish.Plugin.Aggregation;

/// <summary>
/// Executes explicit writes or streams completed, bounded JSON results. Never retries a child.
/// </summary>
/// <param name="executor">The executor included in this aggregation workflow handler.</param>
/// <param name="admission">The admission included in this aggregation workflow handler.</param>
internal sealed class AggregationWorkflowHandler(IInternalRouteGraphExecutor executor, AggregationAdmission admission)
{
    /// <summary>
    /// Records the result of one step in the aggregation workflow handler.
    /// </summary>
    /// <param name="child">The child included in this outcome.</param>
    /// <param name="method">The method included in this outcome.</param>
    private sealed class Outcome(string child, string method)
    {
        public string Child { get; } = child;
        public string Method { get; } = method;
        public string State { get; set; } = "skipped";
        public int? Status { get; set; }
        public string? Code { get; set; }
    }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Checks the conditions for policy failure.
    /// </summary>
    /// <param name="status">The status used for aggregation workflow handler.</param>
    private static bool PolicyFailure(int status) => status is 401 or 403 or 429;

    /// <summary>
    /// Handles the current operation for aggregation workflow handler.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="config">The config used for aggregation workflow handler.</param>
    public async Task InvokeAsync(HttpContext context, CompiledAggregation config)
    {
        var plan = config.Graph!;
        if (plan.AllowWrites && !AggregationGraphCompiler.WriteMethod(context.Request.Method))
        {
            AggregationHandler.Fail(context, 405);
            return;
        }
        context.Response.Headers.CacheControl = "no-store";
        using var reservation = admission.TryAcquire(AggregationGraphCompiler.Reservation(config));
        if (reservation == null)
        {
            AggregationHandler.Fail(context, 503);
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(config.TimeoutSeconds));
        var results = new ConcurrentDictionary<string, JsonElement>(StringComparer.Ordinal);
        var outcomes = config.Children.Select((child, index) => new Outcome(child.Name, plan.Nodes[index].Method)).ToArray();
        var failed = new bool[outcomes.Length];
        var started = new bool[outcomes.Length];
        var rawBytes = 0;
        var outputBytes = 0;
        var status = 200;
        using var outputGate = new SemaphoreSlim(1);

        try
        {
            var parentBody = await ReadBodyAsync(context, plan, deadline.Token);
            await using var graph = await executor.PrepareGraphAsync(context, config.Children.Select(c => c.RouteUid).ToArray(), config.MaxChildBytes, deadline.Token);
            using var slots = new SemaphoreSlim(config.Parallelism);

            void Failure(int index, Exception error)
            {
                var item = outcomes[index];
                failed[index] = true;
                item.Status = error is OperationCanceledException ? 504 : error is InternalRouteException known ? known.StatusCode : 502;
                item.Code = PolicyFailure(item.Status.Value) ? "child_policy" : error is OperationCanceledException ? "deadline" : "child_failed";
                if (item.State != "completed")
                {
                    item.State = !started[index] && error is OperationCanceledException ? "skipped" :
                        started[index] && item.Method != "GET" && !PolicyFailure(item.Status.Value) ? "uncertain" : "failed";
                }

                if (error is OperationCanceledException || !plan.AllowPartial || !plan.Nodes[index].Optional || PolicyFailure(item.Status.Value) || item.Status == 400)
                {
                    throw new InternalRouteException(item.Status.Value, item.Code);
                }
            }
            foreach (var level in plan.Levels)
            {
                var ready = new List<int>();

                foreach (var index in level)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var node = plan.Nodes[index];

                    try
                    {
                        if (node.Dependencies.Any(dependency => failed[dependency]))
                        {
                            failed[index] = true;
                            outcomes[index].Status = 424;
                            outcomes[index].Code = "dependency_failed";
                            if (!plan.AllowPartial || !node.Optional)
                            {
                                throw new InternalRouteException(424, "dependency_failed");
                            }

                            continue;
                        }

                        var call = AggregationGraphCompiler.Resolve(config.Children[index], node, context, results);
                        var body = ResolveBody(node, parentBody, results, plan.MaxRequestBytes);
                        await graph.PrepareChildAsync(index, new(call) { Method = node.Method, Body = body, ContentType = body.Length == 0 ? null : "application/json" }, deadline.Token);
                        ready.Add(index);
                    }
                    catch (InternalRouteException error) when (error.StatusCode == 424)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        Failure(index, error);
                    }
                }

                Exception? fatal = null;

                async Task Execute(int index)
                {
                    var acquired = false;

                    try
                    {
                        await slots.WaitAsync(deadline.Token);
                        acquired = true;
                        started[index] = true;
                        var response = await graph.ExecuteAsync(index, deadline.Token);
                        if (PolicyFailure(response.StatusCode) || response.StatusCode == 504)
                        {
                            throw new InternalRouteException(response.StatusCode, "child_policy");
                        }

                        if (response.StatusCode is < 200 or >= 300)
                        {
                            throw new InternalRouteException(502, "child_response");
                        }

                        // A successful write response acknowledges completion, even if its result cannot be composed.
                        outcomes[index].State = "completed";
                        outcomes[index].Status = response.StatusCode;
                        if (!string.IsNullOrEmpty(response.ContentEncoding) && !response.ContentEncoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InternalRouteException(502, "child_encoding");
                        }

                        if (response.Body.Length > config.MaxChildBytes || Interlocked.Add(ref rawBytes, response.Body.Length) > config.MaxCombinedBytes)
                        {
                            throw new InternalRouteException(502, "combined_response_limit");
                        }

                        JsonElement result;
                        if (response.StatusCode == 204)
                        {
                            result = JsonSerializer.SerializeToElement<object?>(null);
                        }
                        else
                        {
                            if (!AggregationHandler.ValidJsonType(response.ContentType))
                            {
                                throw new InternalRouteException(502, "child_content_type");
                            }

                            using var document = JsonDocument.Parse(response.Body, new JsonDocumentOptions { MaxDepth = 64 });
                            result = document.RootElement.Clone();
                        }
                        results[config.Children[index].Name] = result;
                        if (plan.Stream)
                        {
                            await outputGate.WaitAsync(deadline.Token);

                            try
                            {
                                using var buffer = Encode(new { type = "result", child = config.Children[index].Name, status = response.StatusCode, result }, config.MaxCombinedBytes - outputBytes - 4097);
                                if (!context.Response.HasStarted)
                                {
                                    context.Response.ContentType = "application/x-ndjson";
                                }

                                await WriteEventAsync(context, buffer, deadline.Token);
                                outputBytes += (int)buffer.Length + 1;
                            }
                            finally
                            {
                                outputGate.Release();
                            }
                        }
                    }
                    catch (Exception error)
                    {
                        try
                        {
                            Failure(index, error);
                        }
                        catch (Exception failure)
                        {
                            Interlocked.CompareExchange(ref fatal, failure, null);
                            await deadline.CancelAsync();
                        }
                    }
                    finally
                    {
                        if (acquired)
                        {
                            slots.Release();
                        }
                    }
                }
                await Task.WhenAll(ready.Select(Execute));
                if (fatal != null)
                {
                    throw fatal;
                }
            }

            deadline.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            status = 504;
        }
        catch (InternalRouteException error)
        {
            status = error.StatusCode;
        }
        catch (Exception)
        {
            status = 502;
        }

        if (context.RequestAborted.IsCancellationRequested)
        {
            context.RequestAborted.ThrowIfCancellationRequested();
        }

        // Never include buffered data in an authorization failure. Earlier stream events cannot be retracted.
        if (PolicyFailure(status))
        {
            results.Clear();
        }

        var complete = status == 200 && failed.All(value => !value);

        object Summary(bool includeResults) => new
        {
            type = "summary",
            complete,
            status,
            results = includeResults ? results : null,
            outcomes
        };
        using var terminal = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        terminal.CancelAfter(TimeSpan.FromSeconds(1));

        try
        {
            AggregationGraphHandler.BoundedAggregateBuffer buffer;

            try
            {
                buffer = Encode(Summary(!plan.Stream), plan.Stream ? 4095 : config.MaxCombinedBytes);
            }
            catch (InternalRouteException)
            {
                results.Clear();
                status = 502;
                complete = false;
                buffer = Encode(Summary(false), 4095);
            }

            using (buffer)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = status;
                    context.Response.ContentType = plan.Stream ? "application/x-ndjson" : "application/json";
                }
                if (plan.Stream)
                {
                    await WriteEventAsync(context, buffer, terminal.Token);
                }
                else
                {
                    context.Response.ContentLength = buffer.Length;
                    await context.Response.Body.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), terminal.Token);
                }
            }
            AggregationHandler.Record(status);
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            context.Abort();
        }
    }

    /// <summary>
    /// Handles encode aggregation workflow handler.
    /// </summary>
    /// <param name="value">The value used for aggregation workflow handler.</param>
    /// <param name="limit">The maximum value the operation allows.</param>
    private static AggregationGraphHandler.BoundedAggregateBuffer Encode<T>(T value, int limit)
    {
        if (limit < 1)
        {
            throw new InternalRouteException(502, "combined_response_limit");
        }

        var buffer = new AggregationGraphHandler.BoundedAggregateBuffer(limit);

        try
        {
            using var writer = new Utf8JsonWriter(buffer);
            JsonSerializer.Serialize(writer, value, Json);
            writer.Flush();
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes event to the supplied destination.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    private static async Task WriteEventAsync(HttpContext context, MemoryStream buffer, CancellationToken cancellationToken)
    {
        await context.Response.Body.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), cancellationToken);
        await context.Response.Body.WriteAsync("\n"u8.ToArray(), cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// Resolves body using the available inputs.
    /// </summary>
    /// <param name="node">The node used for aggregation workflow handler.</param>
    /// <param name="parent">The parent used for aggregation workflow handler.</param>
    /// <param name="results">The results used for aggregation workflow handler.</param>
    /// <param name="limit">The maximum value the operation allows.</param>
    private static byte[] ResolveBody(CompiledAggregateNode node, JsonElement? parent,
        IReadOnlyDictionary<string, JsonElement> results, int limit)
    {
        if (node.Body is not { } selection)
        {
            return [];
        }

        var source = selection.Source == "parent" ? parent ?? throw new InternalRouteException(400, "parent_body_required") :
            results.TryGetValue(selection.Child!, out var result) ? result : throw new InternalRouteException(502, "dependency_failed");

        try
        {
            var value = AggregationGraphCompiler.Select(source, selection.Pointer);
            using var buffer = Encode(value, limit);
            return buffer.ToArray();
        }
        catch (InternalRouteException error) when (selection.Source == "parent")
        {
            throw new InternalRouteException(error.Code == "combined_response_limit" ? 413 : 400, "invalid_parent_selection");
        }
    }

    /// <summary>
    /// Reads body for the current operation.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="plan">The plan used for aggregation workflow handler.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    private static async Task<JsonElement?> ReadBodyAsync(HttpContext context, CompiledAggregateGraph plan, CancellationToken cancellationToken)
    {
        var needsBody = plan.Nodes.Any(node => node.Body?.Source == "parent");
        var hasBody = context.Request.ContentLength > 0 || context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true;
        if (!needsBody)
        {
            if (hasBody)
            {
                throw new InternalRouteException(400, "unexpected_parent_body");
            }

            return null;
        }
        if (!AggregationHandler.ValidJsonType(context.Request.ContentType))
        {
            throw new InternalRouteException(415, "parent_content_type");
        }

        if (context.Request.ContentLength > plan.MaxRequestBytes)
        {
            throw new InternalRouteException(413, "parent_body_limit");
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];

        while (true)
        {
            var count = await context.Request.Body.ReadAsync(chunk, cancellationToken);
            if (count == 0)
            {
                break;
            }

            if (buffer.Length + count > plan.MaxRequestBytes)
            {
                throw new InternalRouteException(413, "parent_body_limit");
            }

            buffer.Write(chunk, 0, count);
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), new JsonDocumentOptions { MaxDepth = 64 });
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new InternalRouteException(400, "invalid_parent_json");
        }
    }
}

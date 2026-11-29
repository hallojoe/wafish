using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Services;

namespace Wafish.Plugin.Aggregation;

/// <summary>
/// Prepares and dispatches the child calls defined by an aggregation workflow.
/// </summary>
/// <param name="executor">The executor included in this aggregation graph handler.</param>
/// <param name="admission">The admission included in this aggregation graph handler.</param>
public sealed class AggregationGraphHandler(IInternalRouteGraphExecutor executor, AggregationAdmission admission)
{
    /// <summary>
    /// Records the child name and public error details for a failed aggregate call.
    /// </summary>
    /// <param name="Child">The child included in this child failure.</param>
    /// <param name="Status">The status included in this child failure.</param>
    /// <param name="Code">The code included in this child failure.</param>
    private sealed record ChildFailure(string Child, int Status, string Code);
    private static readonly HashSet<string> PublicFailures = ["child_policy", "child_response", "child_content_type", "dependency_failed",
        "result_pointer_missing", "invalid_result_input", "combined_response_limit", "child_authorization", "child_external_login",
        "child_claims", "child_principal", "forwarding_failed", "response_limit", "child_route_mismatch"];

    /// <summary>
    /// Executes child routes in dependency order and composes their results for the caller.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="config">The compiled aggregation policy that defines child calls and execution limits.</param>
    public async Task InvokeAsync(HttpContext context, CompiledAggregation config)
    {
        var plan = config.Graph ?? throw new ArgumentException("An aggregate graph is required.");
        if (plan.AllowWrites || plan.Stream)
        {
            await new AggregationWorkflowHandler(executor, admission).InvokeAsync(context, config);
            return;
        }
        if (context.Request.ContentLength > 0 || context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
        {
            AggregationHandler.Fail(context, 400);
            return;
        }

        using var reservation = admission.TryAcquire(4L * config.Children.Length * config.MaxChildBytes + 2L * config.MaxCombinedBytes);
        if (reservation == null)
        {
            AggregationHandler.Fail(context, 503);
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(config.TimeoutSeconds));
        var results = new ConcurrentDictionary<string, JsonElement>(StringComparer.Ordinal);
        var failures = new ChildFailure?[config.Children.Length];
        var total = 0;
        var cache = plan.CacheSeconds != null ? context.RequestServices.GetRequiredService<AggregateResponseCache>() : null;
        string? cacheKey = null;
        var capturedCalls = new InternalRouteCall[config.Children.Length];
        var capturedResponses = new InternalRouteResponse[config.Children.Length];
        var cacheStart = cache?.Now;

        try
        {
            await using (var graph = await executor.PrepareGraphAsync(context, config.Children.Select(child => child.RouteUid).ToArray(), config.MaxChildBytes, deadline.Token))
            {
                if (cache != null)
                {
                    if (graph is not IInternalRouteCacheReplay replay)
                    {
                        throw new InternalRouteException(503, "cache_replay_unavailable");
                    }

                    cacheKey = AggregateResponseCache.Key(context, config, graph.SnapshotVersion);
                    // Recheck each child's current policy and cache identity before returning the stored aggregate.
                    if (cacheKey != null && cache.Get(cacheKey) is { } hit)
                    {
                        for (var i = 0; i < hit.Calls.Length; i++)
                            await graph.PrepareChildAsync(i, new(hit.Calls[i]), deadline.Token);

                        foreach (var index in plan.Levels.SelectMany(level => level))
                        {
                            var checkedResponse = await replay.ReplayAsync(index, hit.Responses[index], deadline.Token);
                            if (checkedResponse.StatusCode is 401 or 403 or 429 or 504)
                            {
                                throw new InternalRouteException(checkedResponse.StatusCode, "child_policy");
                            }

                            if (checkedResponse.StatusCode is < 200 or >= 300 || checkedResponse.CacheIdentity != hit.Responses[index].CacheIdentity)
                            {
                                throw new InternalRouteException(503, "cached_identity_changed");
                            }
                        }

                        deadline.Token.ThrowIfCancellationRequested();
                        context.Response.ContentType = "application/json";
                        context.Response.ContentLength = hit.Body.Length;
                        await context.Response.Body.WriteAsync(hit.Body, deadline.Token);
                        AggregationHandler.Record(200);
                        return;
                    }
                }

                using var slots = new SemaphoreSlim(config.Parallelism);

                void Failure(int index, Exception error)
                {
                    if (error is OperationCanceledException)
                    {
                        throw error;
                    }

                    var status = error is InternalRouteException failure ? failure.StatusCode : 502;
                    var code = error is InternalRouteException known && PublicFailures.Contains(known.Code) ? known.Code : "child_response";
                    if (!plan.AllowPartial || !plan.Nodes[index].Optional || status is 400 or 401 or 403 or 429)
                    {
                        throw new InternalRouteException(status, code);
                    }

                    failures[index] = new(config.Children[index].Name, status, code);
                }
                // Finish each dependency level before preparing child calls that use its results.
                foreach (var level in plan.Levels)
                {
                    var ready = new List<int>();

                    foreach (var index in level)
                    {
                        deadline.Token.ThrowIfCancellationRequested();

                        try
                        {
                            if (plan.Nodes[index].Dependencies.Any(dependency => failures[dependency] != null))
                            {
                                throw new InternalRouteException(424, "dependency_failed");
                            }

                            var call = AggregationGraphCompiler.Resolve(config.Children[index], plan.Nodes[index], context, results);
                            capturedCalls[index] = call;
                            await graph.PrepareChildAsync(index, new(call), deadline.Token);
                            ready.Add(index);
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
                            var response = await graph.ExecuteAsync(index, deadline.Token);
                            capturedResponses[index] = response;
                            if (response.StatusCode is 401 or 403 or 429 or 504)
                            {
                                throw new InternalRouteException(response.StatusCode, "child_policy");
                            }

                            if (response.StatusCode is < 200 or >= 300 || !string.IsNullOrEmpty(response.ContentEncoding) && !response.ContentEncoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
                            {
                                throw new InternalRouteException(502, "child_response");
                            }

                            if (Interlocked.Add(ref total, response.Body.Length) > config.MaxCombinedBytes)
                            {
                                throw new InternalRouteException(502, "combined_response_limit");
                            }

                            if (response.StatusCode == 204)
                            {
                                results[config.Children[index].Name] = JsonSerializer.SerializeToElement<object?>(null);
                            }
                            else
                            {
                                if (!AggregationHandler.ValidJsonType(response.ContentType))
                                {
                                    throw new InternalRouteException(502, "child_content_type");
                                }

                                using var document = JsonDocument.Parse(response.Body, new JsonDocumentOptions { MaxDepth = 64 });
                                results[config.Children[index].Name] = document.RootElement.Clone();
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
            }
            deadline.Token.ThrowIfCancellationRequested();
            var ordered = config.Children.Where(child => results.ContainsKey(child.Name)).ToDictionary(child => child.Name, child => results[child.Name], StringComparer.Ordinal);
            JsonElement composed;
            if (plan.Composer is { } name)
            {
                var composer = context.RequestServices.GetServices<IAggregateComposer>().Single(c => c.Name == name);
                composed = await composer.ComposeAsync(new ReadOnlyDictionary<string, JsonElement>(ordered), deadline.Token);
            }
            else if (plan.Composition.Count > 0)
            {
                var selected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

                foreach (var field in plan.Composition.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (results.TryGetValue(field.Value.Child, out var body))
                    {
                        selected[field.Key] = AggregationGraphCompiler.Select(body, field.Value.Pointer);
                    }
                }

                composed = JsonSerializer.SerializeToElement(selected);
            }
            else
            {
                composed = JsonSerializer.SerializeToElement(ordered);
            }

            deadline.Token.ThrowIfCancellationRequested();
            using var buffer = new BoundedAggregateBuffer(config.MaxCombinedBytes);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                if (plan.AllowPartial)
                {
                    writer.WriteStartObject();
                    writer.WriteBoolean("complete", failures.All(failure => failure == null));
                    writer.WritePropertyName("results");
                    composed.WriteTo(writer);
                    writer.WriteStartArray("errors");

                    foreach (var failure in failures.OfType<ChildFailure>())
                    {
                        writer.WriteStartObject();
                        writer.WriteString("child", failure.Child);
                        writer.WriteNumber("status", failure.Status);
                        writer.WriteString("code", failure.Code);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                else
                {
                    composed.WriteTo(writer);
                }

                writer.Flush();
            }
            if (cacheKey != null && capturedResponses.All(response => response is { CacheLifetime: not null, CacheIdentity: not null }))
            {
                var lifetime = TimeSpan.FromSeconds(plan.CacheSeconds!.Value);

                foreach (var response in capturedResponses)
                {
                    if (response.CacheLifetime!.Value < lifetime)
                    {
                        lifetime = response.CacheLifetime.Value;
                    }
                }

                cache!.Store(cacheKey, capturedCalls, capturedResponses, buffer.ToArray(), cacheStart!.Value + lifetime);
            }
            context.Response.ContentType = "application/json";
            context.Response.ContentLength = buffer.Length;
            await context.Response.Body.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), deadline.Token);
            AggregationHandler.Record(200);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (cacheKey != null)
            {
                cache!.Evict(cacheKey);
            }

            throw;
        }
        catch (OperationCanceledException)
        {
            if (cacheKey != null)
            {
                cache!.Evict(cacheKey);
            }

            AggregationHandler.Fail(context, 504);
        }
        catch (InternalRouteException error)
        {
            if (cacheKey != null)
            {
                cache!.Evict(cacheKey);
            }

            AggregationHandler.Fail(context, error.StatusCode);
        }
        catch (Exception) when (!context.Response.HasStarted)
        {
            if (cacheKey != null)
            {
                cache!.Evict(cacheKey);
            }

            AggregationHandler.Fail(context, 502);
        }
    }

    /// <summary>
    /// Limits the memory used to buffer a child response.
    /// </summary>
    /// <param name="limit">The maximum value the operation allows.</param>
    internal sealed class BoundedAggregateBuffer(int limit) : MemoryStream(Math.Min(limit, 4096))
    {
        /// <summary>
        /// Writes the supplied bytes through the bounded aggregate buffer stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Length + buffer.Length > limit)
            {
                throw new InternalRouteException(502, "combined_response_limit");
            }

            var bytes = buffer.ToArray();
            base.Write(bytes, 0, bytes.Length);
        }

        /// <summary>
        /// Writes the supplied bytes through the bounded aggregate buffer stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="offset">The zero-based index of the first byte to write.</param>
        /// <param name="count">The number of bytes to write from the buffer.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > limit)
            {
                throw new InternalRouteException(502, "combined_response_limit");
            }

            base.Write(buffer, offset, count);
        }
    }
}

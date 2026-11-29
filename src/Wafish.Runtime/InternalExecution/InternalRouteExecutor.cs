using Wafish.Plugin.ExternalLogin;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wafish.Dashboard.Infrastructure.Plugin;
using Wafish.Plugin.ClaimsTransform;
using Wafish.Plugin.RouteAuthorization;
using Wafish.Services;
using Yarp.ReverseProxy.Model;
using Yarp.ReverseProxy.Forwarder;

namespace Wafish.Runtime.InternalExecution;

/// <summary>
/// Prepares and executes gateway routes from inside another request.
/// </summary>
/// <param name="services">The service provider used to resolve dependencies.</param>
/// <param name="snapshots">The snapshots included in this internal route executor.</param>
/// <param name="domains">The domains included in this internal route executor.</param>
internal sealed class InternalRouteExecutor(IServiceProvider services, IGatewaySnapshotPublisher snapshots,
    PluginRuntimeDomainManager domains) : IInternalRouteExecutor, IInternalRouteGraphExecutor, IHostedService, IAsyncDisposable
{
    private readonly IServiceProvider _services = services;
    private readonly PluginRuntimeDomainManager _domains = domains;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly HashSet<Batch> _batches = [];
    private Generation? _current;
    private Task? _stop;

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => DisposeAsync().AsTask().WaitAsync(cancellationToken);

    /// <inheritdoc/>
    public async Task<IInternalRouteBatch> PrepareAsync(HttpContext parent, IReadOnlyList<InternalRouteCall> calls, int maxResponseBytes, CancellationToken cancellationToken)
    {
        var batch = await CreateBatchAsync(parent, calls, maxResponseBytes, cancellationToken);

        try
        {
            await batch.PrepareAsync();
            return batch;
        }
        catch
        {
            await batch.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<IInternalRouteGraph> PrepareGraphAsync(HttpContext parent, IReadOnlyList<string> routeUids, int maxResponseBytes, CancellationToken cancellationToken) =>
        await CreateBatchAsync(parent, routeUids.Select(uid => new InternalRouteCall(uid, "/")).ToArray(), maxResponseBytes, cancellationToken);

    /// <summary>
    /// Validates call before it is used.
    /// </summary>
    /// <param name="call">The call to check before use.</param>
    private static void ValidateCall(InternalRouteCall call)
    {
        if (string.IsNullOrEmpty(call.RouteUid) || call.RouteUid.Length > 256 || string.IsNullOrEmpty(call.Path) || call.Path.Length > 8192 || !call.Path.StartsWith('/') || call.Path.StartsWith("//") ||
            call.Path.IndexOfAny(['\\', '?', '#']) >= 0 || call.Path.Any(char.IsControl) || call.QueryString == null || call.QueryString.Length > 8192 ||
            call.QueryString.Length > 0 && !call.QueryString.StartsWith('?') || call.QueryString.Any(char.IsControl) || call.ForwardHeaders?.Count > 32 ||
            call.ForwardHeaders?.Any(header => string.IsNullOrWhiteSpace(header) || header.Length > 256 || header.Any(char.IsControl)) == true)
        {
            throw new InternalRouteException(400, "invalid_child_request");
        }
    }

    /// <summary>
    /// Creates batch from the supplied inputs.
    /// </summary>
    /// <param name="parent">The HTTP context that carries the request and response.</param>
    /// <param name="calls">The calls used for internal route executor.</param>
    /// <param name="maxResponseBytes">The max response bytes used for internal route executor.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    private async Task<Batch> CreateBatchAsync(HttpContext parent, IReadOnlyList<InternalRouteCall> calls, int maxResponseBytes, CancellationToken cancellationToken)
    {
        if (calls.Count is < 1 or > 8 || maxResponseBytes is < 1 or > 4 * 1024 * 1024)
        {
            throw new InternalRouteException(400, "invalid_batch");
        }

        foreach (var call in calls)
        {
            ValidateCall(call);
        }

        calls = calls.Select(c => c with { ForwardHeaders = c.ForwardHeaders?.ToArray() }).ToArray();
        var publication = GatewayPublicationCoordinator.For(snapshots).Gate;
        if (!await publication.WaitAsync(0, cancellationToken))
        {
            throw new InternalRouteException(503, "configuration_transition");
        }

        Batch batch;

        try
        {
            lock (_gate)
            {
                if (_stop != null)
                {
                    throw new InternalRouteException(503, "stopping");
                }

                var snapshot = snapshots.Current;
                var endpoints = _services.GetRequiredService<EndpointDataSource>().Endpoints;
                // Routing must have applied the complete candidate before an internal batch can enter.
                var proxy = endpoints.Where(e => e.Metadata.GetMetadata<RouteModel>() != null).ToArray();
                var expectedRoutes = snapshot.Routes.ToDictionary(r => r.RouteId, r => r.Order == null ? r with { Order = int.MaxValue } : r, StringComparer.Ordinal);
                var expectedClusters = snapshot.Clusters.ToDictionary(c => c.ClusterId, StringComparer.Ordinal);
                if (snapshot.Routes.Length != proxy.Length || proxy.Any(e =>
                {
                    var model = e.Metadata.GetMetadata<RouteModel>()!;
                    return !expectedRoutes.TryGetValue(model.Config.RouteId, out var expected) || !(model.Config with { Order = model.Config.Order ?? int.MaxValue }).Equals(expected) ||
                        model.Cluster is { } cluster && (!expectedClusters.TryGetValue(cluster.ClusterId, out var config) || !(cluster.Model.Config with { Destinations = cluster.Destinations.ToDictionary(d => d.Key, d => d.Value.Model.Config) }).Equals(config));
                }))
                {
                    throw new InternalRouteException(503, "routing_transition");
                }

                if (parent.GetEndpoint()?.Metadata.GetMetadata<RouteModel>() is { } parentRoute &&
                    (!expectedRoutes.TryGetValue(parentRoute.Config.RouteId, out var expectedParent) || !(parentRoute.Config with { Order = parentRoute.Config.Order ?? int.MaxValue }).Equals(expectedParent)))
                {
                    throw new InternalRouteException(503, "routing_transition");
                }

                var lease = _domains.AcquireInternalLease(parent, out var domain);

                try
                {
                    if (_current?.Snapshot != snapshot)
                    {
                        var next = new Generation(_services, snapshot, endpoints);
                        var previous = _current;
                        _current = next;
                        previous?.Release();
                    }
                    _current.Acquire();

                    try
                    {
                        batch = new Batch(this, _current, domain, lease, parent, calls, maxResponseBytes, cancellationToken);
                    }
                    catch
                    {
                        _current.Release();
                        throw;
                    }

                    _batches.Add(batch);
                }
                catch
                {
                    lease.Dispose();
                    throw;
                }
            }
        }
        finally
        {
            publication.Release();
        }

        return batch;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
            return new(_stop ??= StopCoreAsync());
    }

    /// <summary>
    /// Stops core and waits for its work to finish.
    /// </summary>
    private async Task StopCoreAsync()
    {
        await Task.Yield();
        List<Exception> errors = [];

        try
        {
            await _shutdown.CancelAsync();
        }
        catch (Exception error)
        {
            errors.Add(error);
        }

        Batch[] batches;
        lock (_gate)
            batches = _batches.ToArray();

        foreach (var batch in batches)
        {
            try
            {
                await batch.DisposeAsync();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }

        lock (_gate)
        {
            _current?.Release();
            _current = null;
        }

        _shutdown.Dispose();
        if (errors.Count > 0)
        {
            throw new AggregateException(errors);
        }
    }

    /// <summary>
    /// Coordinates generation operations for the gateway runtime.
    /// </summary>
    private sealed class Generation : IDisposable
    {
        private int _references = 1;
        public GatewaySnapshot Snapshot { get; }
        public FrozenRouteMatcher Matcher { get; }
        public RequestDelegate ExecutePolicies { get; }
        public Dictionary<string, CapturedRoute> Routes { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Creates an instance of <see cref="Generation"/> with the supplied inputs.
        /// </summary>
        /// <param name="host">The service provider used to resolve dependencies.</param>
        /// <param name="snapshot">The compiled routes, clusters, and policies to use for this operation.</param>
        /// <param name="endpoints">The endpoints used for generation.</param>
        public Generation(IServiceProvider host, GatewaySnapshot snapshot, IReadOnlyList<Endpoint> endpoints)
        {
            Snapshot = snapshot;
            var pipeline = new ApplicationBuilder(host);
            pipeline.UseRequestTimeouts();
            pipeline.UseRateLimiter();
            pipeline.Run(context => context.GetEndpoint()!.RequestDelegate!(context));
            ExecutePolicies = pipeline.Build();
            Matcher = new(host, endpoints);
            var clusters = new Dictionary<ClusterState, (ClusterModel Model, CapturedDestination[] Destinations)>();

            foreach (var endpoint in endpoints)
            {
                if (endpoint.Metadata.GetMetadata<RouteModel>() is not { Cluster: { } cluster } route)
                {
                    continue;
                }

                var uid = snapshot.RouteUidsById.GetValueOrDefault(route.Config.RouteId);
                if (uid == null)
                {
                    continue;
                }

                if (!clusters.TryGetValue(cluster, out var captured))
                {
                    var available = cluster.DestinationsState.AvailableDestinations.Select(d => d.DestinationId).ToHashSet(StringComparer.Ordinal);
                    var destinations = cluster.Destinations.Values.Select(d => new CapturedDestination(d, new(d.DestinationId, d.Model), available.Contains(d.DestinationId))).ToArray();
                    captured = (cluster.Model, destinations);
                    clusters.Add(cluster, captured);
                }
                Routes[uid] = new(endpoint, route, cluster, captured.Model, captured.Destinations);
            }
        }

        /// <summary>
        /// Handles acquire generation.
        /// </summary>
        public void Acquire() => Interlocked.Increment(ref _references);

        /// <summary>
        /// Releases generation so it can be reused or cleaned up.
        /// </summary>
        public void Release()
        {
            if (Interlocked.Decrement(ref _references) == 0)
            {
                Dispose();
            }
        }

        /// <inheritdoc/>
        public void Dispose() => Matcher.Dispose();
    }

    /// <summary>
    /// Holds the destination data selected when preparing an internal call.
    /// </summary>
    /// <param name="Source">The source included in this captured destination.</param>
    /// <param name="Frozen">The frozen included in this captured destination.</param>
    /// <param name="Available">The available included in this captured destination.</param>
    private sealed record CapturedDestination(DestinationState Source, DestinationState Frozen, bool Available);

    /// <summary>
    /// Holds the route data selected when preparing an internal call.
    /// </summary>
    /// <param name="Endpoint">The endpoint included in this captured route.</param>
    /// <param name="Route">The route included in this captured route.</param>
    /// <param name="SourceCluster">The source cluster included in this captured route.</param>
    /// <param name="Cluster">The cluster included in this captured route.</param>
    /// <param name="Destinations">The destinations included in this captured route.</param>
    private sealed record CapturedRoute(Endpoint Endpoint, RouteModel Route, ClusterState SourceCluster, ClusterModel Cluster, CapturedDestination[] Destinations)
    {
        /// <summary>
        /// Creates feature from the supplied inputs.
        /// </summary>
        public IReverseProxyFeature CreateFeature()
        {
            var available = new List<DestinationState>();
            var live = SourceCluster.DestinationsState.AvailableDestinations;

            foreach (var d in Destinations)
            {
                // Follow native health availability only while the source still represents this captured destination.
                var unchanged = ReferenceEquals(SourceCluster.Model, Cluster) && ReferenceEquals(d.Source.Model, d.Frozen.Model) &&
                    SourceCluster.Destinations.TryGetValue(d.Source.DestinationId, out var current) && ReferenceEquals(current, d.Source);
                if (unchanged)
                {
                    d.Frozen.Health.Active = d.Source.Health.Active;
                    d.Frozen.Health.Passive = d.Source.Health.Passive;
                }
                if (unchanged ? live.Contains(d.Source) : d.Available)
                {
                    available.Add(d.Frozen);
                }
            }

            return new ReverseProxyFeature
            {
                Route = Route,
                Cluster = Cluster,
                AllDestinations = Destinations.Select(d => d.Frozen).ToArray(),
                AvailableDestinations = available
            };
        }
    }

    /// <summary>
    /// Exposes the route and destinations selected for this request.
    /// </summary>
    /// <param name="Feature">The feature included in this pinned proxy feature.</param>
    internal sealed record PinnedProxyFeature(IReverseProxyFeature Feature);

    /// <summary>
    /// Handles restore proxy feature.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    internal static void RestoreProxyFeature(HttpContext context)
    {
        if (context.Features.Get<PinnedProxyFeature>() is { } pinned)
        {
            context.Features.Set(pinned.Feature);
        }
    }

    /// <summary>
    /// Coordinates replay feature operations for the gateway runtime.
    /// </summary>
    /// <param name="response">The response included in this replay feature.</param>
    private sealed class ReplayFeature(InternalRouteResponse response)
    {
        public InternalRouteResponse Response { get; } = response;
        public bool Reached { get; set; }
    }

    /// <summary>
    /// Reuses the recorded result for at forwarder.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    internal static async Task ReplayAtForwarderAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Features.Get<ReplayFeature>() is not { } replay)
        {
            await next(context);
            return;
        }
        replay.Reached = true;
        context.Response.StatusCode = replay.Response.StatusCode;
        context.Response.ContentType = replay.Response.ContentType;
        context.Response.ContentLength = replay.Response.Body.Length;
        await context.Response.Body.WriteAsync(replay.Response.Body, context.RequestAborted);
    }

    /// <summary>
    /// Owns the prepared child calls and their resources for one internal route execution.
    /// </summary>
    private sealed class Batch : IInternalRouteBatch, IInternalRouteGraph, IInternalRouteCacheReplay
    {
        private readonly InternalRouteExecutor _owner;
        private readonly Generation _generation;
        private readonly PluginRuntimeDomain _domain;
        private readonly PluginRuntimeDomainLease _lease;
        private readonly HttpContext _parent;
        private readonly IReadOnlyList<InternalRouteCall> _calls;
        private readonly int _maxBytes;
        private readonly CancellationTokenSource _cancel;
        private readonly Child?[] _children;
        private readonly bool[] _preparing;
        private readonly object _gate = new();
        private readonly List<Task> _running = [];
        private Task? _dispose;
        private Task? _preparation;
        private readonly ActivityContext _activity;
        public long SnapshotVersion => _generation.Snapshot.Version;

        /// <summary>
        /// Creates an instance of <see cref="Batch"/> with the supplied inputs.
        /// </summary>
        /// <param name="owner">The owner used for batch.</param>
        /// <param name="generation">The generation used for batch.</param>
        /// <param name="domain">The domain used for batch.</param>
        /// <param name="lease">The lease used for batch.</param>
        /// <param name="parent">The HTTP context that carries the request and response.</param>
        /// <param name="calls">The calls used for batch.</param>
        /// <param name="maxBytes">The max bytes used for batch.</param>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        public Batch(InternalRouteExecutor owner, Generation generation, PluginRuntimeDomain domain, PluginRuntimeDomainLease lease, HttpContext parent, IReadOnlyList<InternalRouteCall> calls, int maxBytes, CancellationToken cancellationToken)
        {
            _owner = owner;
            _generation = generation;
            _domain = domain;
            _lease = lease;
            _parent = parent;
            _calls = calls;
            _maxBytes = maxBytes;
            _children = new Child?[calls.Count];
            _preparing = new bool[calls.Count];
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(parent.RequestAborted, cancellationToken, owner._shutdown.Token);
            _activity = Activity.Current?.Context ?? default;
        }

        /// <summary>
        /// Prepares batch for the next stage.
        /// </summary>
        public Task PrepareAsync()
        {
            lock (_gate)
            {
                if (_dispose != null)
                {
                    throw new InternalRouteException(503, "stopping");
                }

                return _preparation ??= PrepareCoreAsync();
            }
        }

        /// <summary>
        /// Prepares core for the next stage.
        /// </summary>
        private async Task PrepareCoreAsync()
        {
            await Task.Yield();

            for (var i = 0; i < _calls.Count; i++)
                await PrepareChildAsync(i, new(_calls[i]), _cancel.Token);
        }

        /// <inheritdoc/>
        public Task PrepareChildAsync(int index, InternalRouteRequest request, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_dispose != null || index < 0 || index >= _children.Length || _preparing[index])
                {
                    throw new InvalidOperationException("Child preparation is unavailable.");
                }

                if (request.Call.RouteUid != _calls[index].RouteUid || request.Method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE") ||
                    request.Body.Length > 1048576 || request.Method == "GET" && (!request.Body.IsEmpty || request.ContentType != null) ||
                    !request.Body.IsEmpty && request.ContentType != "application/json" || request.Body.IsEmpty && request.ContentType != null)
                {
                    throw new InternalRouteException(400, "invalid_graph_request");
                }

                if (request.Method != "GET" && _parent.Request.Method is not ("POST" or "PUT" or "PATCH" or "DELETE"))
                {
                    throw new InternalRouteException(400, "unsafe_parent_required");
                }

                ValidateCall(request.Call);
                var call = request.Call with { ForwardHeaders = request.Call.ForwardHeaders?.ToArray() };
                _preparing[index] = true;
                var task = PrepareChildCoreAsync(index, request with { Call = call, Body = request.Body.ToArray() }, cancellationToken);
                _running.Add(task);
                return task;
            }
        }

        /// <summary>
        /// Prepares child core for the next stage.
        /// </summary>
        /// <param name="index">The index used for batch.</param>
        /// <param name="request">The request used for batch.</param>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        private async Task PrepareChildCoreAsync(int index, InternalRouteRequest request, CancellationToken cancellationToken)
        {
            await Task.Yield();
            using var preparationCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token, cancellationToken);
            preparationCancellation.Token.ThrowIfCancellationRequested();
            var call = request.Call;
            if (!_generation.Routes.TryGetValue(call.RouteUid, out var route) || route.Route.Config.Metadata?.ContainsKey("wafish:media") == true || route.Route.Config.Metadata?.ContainsKey("wafish:request-aggregation") == true ||
                _generation.Snapshot.RouteExecutionPlans[route.Route.Config.RouteId].TryGet("redirect", out _))
            {
                throw new InternalRouteException(400, "invalid_child_route");
            }

            if (request.Method != "GET" && (_generation.Snapshot.RouteExecutionPlans[route.Route.Config.RouteId].TryGet("request-retry", out _) ||
                                            _generation.Snapshot.RoutePlugins.GetValueOrDefault(route.Route.Config.RouteId, []).Any(p => p.PluginId.Equals("request-retry", StringComparison.OrdinalIgnoreCase))))
            {
                throw new InternalRouteException(400, "write_retry_forbidden");
            }

            var scope = _owner._services.CreateAsyncScope();
            var response = new BoundedInternalResponse(_maxBytes);
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = PrincipalClaimTransformer.CloneAuthenticatedPrincipal(_parent), RequestAborted = preparationCancellation.Token };
            var child = new Child(context, response, scope, route);
            _children[index] = child;
            context.Features.Set(_parent.Features.Get<GatewayVisitorIdentityFeature>());
            context.Features.Set<IHttpResponseFeature>(response);
            context.Features.Set<IHttpResponseBodyFeature>(response);
            context.Request.Method = request.Method;
            context.Request.Scheme = _parent.Request.Scheme;
            context.Request.Host = _parent.Request.Host;
            context.Request.Path = PathString.FromUriComponent(call.Path);
            context.Request.PathBase = _parent.Request.PathBase;
            context.Request.QueryString = new(call.QueryString);
            context.Request.Protocol = _parent.Request.Protocol;
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = call.Path + call.QueryString;
            context.Connection.RemoteIpAddress = _parent.Connection.RemoteIpAddress;
            context.Connection.LocalIpAddress = _parent.Connection.LocalIpAddress;
            context.Connection.LocalPort = _parent.Connection.LocalPort;
            context.Connection.RemotePort = _parent.Connection.RemotePort;
            context.TraceIdentifier = _parent.TraceIdentifier + ":" + index;

            foreach (var header in new[] { "Authorization", "Cookie" }.Concat(call.ForwardHeaders ?? []))
            {
                if (header.Equals("Host", StringComparison.OrdinalIgnoreCase) || header.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
                    new[] { "Connection", "Content-Length", "Transfer-Encoding", "Forwarded", "Accept-Encoding", "Range", "If-Range", "If-Match", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since" }.Contains(header, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (_parent.Request.Headers.TryGetValue(header, out var value))
                {
                    context.Request.Headers[header] = value;
                }
            }

            if (request.Method != "GET")
            {
                foreach (var header in new[] { "Origin", "X-Wafish-CSRF" })
                {
                    if (_parent.Request.Headers.TryGetValue(header, out var value))
                    {
                        context.Request.Headers[header] = value;
                    }
                }

                child.RequestBody = new MemoryStream(request.Body.ToArray(), writable: false);
                context.Request.Body = child.RequestBody;
                context.Request.ContentLength = request.Body.Length;
                context.Request.ContentType = request.ContentType;
                context.Features.Set<IHttpRequestBodyDetectionFeature>(new RequestBodyDetection(!request.Body.IsEmpty));
            }
            context.Request.Headers.Accept = "application/json";
            context.Request.Headers.AcceptEncoding = "identity";
            PluginRuntimeDomainManager.AttachInternalDomain(context, _domain);
            await Isolated(context, async () =>
            {
                await _generation.Matcher.MatchAsync(context);
                if (!ReferenceEquals(context.GetEndpoint(), route.Endpoint))
                {
                    throw new InternalRouteException(400, "child_route_mismatch");
                }

                if (route.Route.Config.Metadata?.ContainsKey(ExternalLoginCompiler.MetadataKey) == true)
                {
                    var visitor = context.RequestServices.GetService<ExternalLoginRuntime>();
                    var visitorAllowed = false;
                    if (visitor != null)
                    {
                        await visitor.AuthorizeAsync(context, _ =>
                        {
                            visitorAllowed = true;
                            return Task.CompletedTask;
                        }, internalRequest: true);
                    }

                    if (!visitorAllowed)
                    {
                        throw new InternalRouteException(context.Response.StatusCode == 200 ? 403 : context.Response.StatusCode, "child_external_login");
                    }
                }

                var policyProvider = context.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>();
                var policy = await AuthorizationPolicy.CombineAsync(policyProvider, route.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), route.Endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
                if (policy != null && route.Endpoint.Metadata.GetMetadata<IAllowAnonymous>() == null)
                {
                    var evaluator = context.RequestServices.GetRequiredService<IPolicyEvaluator>();
                    var authentication = await evaluator.AuthenticateAsync(policy, context);
                    var result = await evaluator.AuthorizeAsync(policy, authentication, context, context);
                    if (!result.Succeeded)
                    {
                        throw new InternalRouteException(result.Challenged ? 401 : 403, "child_authorization");
                    }
                }

                var principalError = context.RequestServices.GetRequiredService<IGatewayPrincipalTransformer>().Transform(context);
                if (principalError != null)
                {
                    throw new InternalRouteException(principalError.Value, "child_principal");
                }

                var allowed = false;
                await RouteAuthorizationMiddleware.InvokeAsync(context, _ =>
{
    allowed = true;
    return Task.CompletedTask;
});
                if (!allowed)
                {
                    throw new InternalRouteException(context.User.Identities.Any(i => i.IsAuthenticated) ? 403 : 401, "child_authorization");
                }

                allowed = false;
                await ClaimsTransformProvider.InvokeAsync(context, _ =>
{
    allowed = true;
    return Task.CompletedTask;
});
                if (!allowed)
                {
                    throw new InternalRouteException(context.User.Identities.Any(i => i.IsAuthenticated) ? 403 : 401, "child_claims");
                }
            });
            child.CacheIdentity = InternalResponseCachePolicy.Identity(context);
            child.Prepared = true;
        }

        /// <inheritdoc/>
        public Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_dispose != null || index < 0 || index >= _children.Length || _children[index] is not { Prepared: true, Started: false } child)
                {
                    throw new InvalidOperationException("Child execution is unavailable.");
                }

                child.Started = true;
                var task = ExecuteCoreAsync(child, cancellationToken);
                _running.Add(task);
                return task;
            }
        }

        /// <inheritdoc/>
        public Task<InternalRouteResponse> ReplayAsync(int index, InternalRouteResponse response, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_dispose != null || index < 0 || index >= _children.Length || _children[index] is not { Prepared: true, Started: false } child)
                {
                    throw new InvalidOperationException("Child replay is unavailable.");
                }

                if (child.Context.Request.Method != "GET" || response.StatusCode is < 200 or >= 300 || response.Body.Length > _maxBytes ||
                    !string.IsNullOrEmpty(response.ContentEncoding) && !response.ContentEncoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InternalRouteException(400, "invalid_cached_response");
                }

                child.Started = true;
                child.Context.Features.Set(new ReplayFeature(response));
                var task = ExecuteCoreAsync(child, cancellationToken);
                _running.Add(task);
                return task;
            }
        }

        /// <summary>
        /// Runs core for the current operation.
        /// </summary>
        /// <param name="child">The child used for batch.</param>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        private async Task<InternalRouteResponse> ExecuteCoreAsync(Child child, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token, cancellationToken);
            child.Context.RequestAborted = linked.Token;
            await Isolated(child.Context, async () =>
            {
                linked.Token.ThrowIfCancellationRequested();
                child.Context.Features.Set(new PinnedProxyFeature(child.Route.CreateFeature()));
                await _owner._domains.InvokeMiddlewareAsync(child.Context, _generation.ExecutePolicies);
                linked.Token.ThrowIfCancellationRequested();
                await child.Response.CompleteAsync();
                if (child.Context.Features.Get<IForwarderErrorFeature>() is { Error: not ForwarderError.None })
                {
                    throw new InternalRouteException(502, "forwarding_failed");
                }

                if (child.Response.LimitExceeded)
                {
                    throw new InternalRouteException(502, "response_limit");
                }
            });
            if (child.Context.Features.Get<ReplayFeature>() is { Reached: false } && child.Response.StatusCode is >= 200 and < 300)
            {
                throw new InternalRouteException(503, "cache_policy_short_circuit");
            }

            return new(child.Response.StatusCode, child.Response.Headers.ContentType.ToString(), child.Response.Headers.ContentEncoding.ToString(), child.Response.Headers.RetryAfter.ToString(), child.Response.ToArray())
            { CacheLifetime = InternalResponseCachePolicy.Lifetime(child.Response.Headers, _owner._services.GetRequiredService<TimeProvider>().GetUtcNow()), CacheIdentity = child.CacheIdentity };
        }

        /// <summary>
        /// Handles isolated batch.
        /// </summary>
        /// <param name="context">The HTTP context that carries the request and response.</param>
        /// <param name="action">The action used for batch.</param>
        private Task Isolated(HttpContext context, Func<Task> action)
        {
            // HttpContextAccessor uses a mutable AsyncLocal holder. Do not clear the parent's holder in parallel children.
            using (ExecutionContext.SuppressFlow())
                return Task.Run(async () =>
                            {
                                var accessor = context.RequestServices.GetService<IHttpContextAccessor>();
                                if (accessor != null)
                                {
                                    accessor.HttpContext = context;
                                }

                                using var snapshot = RequestExecutionSnapshot.Enter(_generation.Snapshot);
                                using var activity = new Activity("wafish.internal-route");
                                if (_activity.TraceId != default)
                                {
                                    activity.SetParentId(_activity.TraceId, _activity.SpanId, _activity.TraceFlags);
                                }

                                activity.Start();

                                try
                                {
                                    await action();
                                }
                                finally
                                {
                                    if (accessor != null)
                                    {
                                        accessor.HttpContext = null;
                                    }
                                }
                            });
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync()
        {
            lock (_gate)
                return new(_dispose ??= DisposeCoreAsync());
        }

        /// <summary>
        /// Releases resources held by core.
        /// </summary>
        private async Task DisposeCoreAsync()
        {
            await Task.Yield();
            List<Exception> errors = [];

            try
            {
                await _cancel.CancelAsync();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }

            Task? preparation;
            lock (_gate)
                preparation = _preparation;

            if (preparation != null)
            {
                try
                {
                    await preparation;
                }
                catch
                {
                }
            }
            Task[] pending;
            lock (_gate)
                pending = _running.ToArray();

            try
            {
                await Task.WhenAll(pending);
            }
            catch
            { /* Each returned execution task retains its original failure. */ }

            try
            {
                foreach (var child in _children.OfType<Child>())
                {
                    try
                    {
                        await child.Response.CompleteAsync();
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }

                    child.RequestBody?.Dispose();

                    try
                    {
                        child.Response.Dispose();
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }

                    try
                    {
                        await child.Scope.DisposeAsync();
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }

                if (errors.Count > 0)
                {
                    throw new AggregateException(errors);
                }
            }
            finally
            {
                _cancel.Dispose();
                _lease.Dispose();
                _generation.Release();
                lock (_owner._gate)
                    _owner._batches.Remove(this);
            }
        }

        /// <summary>
        /// Groups the values that describe request body detection.
        /// </summary>
        /// <param name="CanHaveBody">The can have body included in this request body detection.</param>
        private sealed record RequestBodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

        /// <summary>
        /// Owns the request scope and bounded response for one prepared child call.
        /// </summary>
        /// <param name="context">The HTTP context that carries the request and response.</param>
        /// <param name="response">The bounded response destination for the internal call.</param>
        /// <param name="scope">The dependency injection scope owned by the internal call.</param>
        /// <param name="route">The route captured for the internal call.</param>
        private sealed class Child(HttpContext context, BoundedInternalResponse response, AsyncServiceScope scope, CapturedRoute route)
        {
            public HttpContext Context { get; } = context;
            public BoundedInternalResponse Response { get; } = response;
            public AsyncServiceScope Scope { get; } = scope;
            public CapturedRoute Route { get; } = route;
            public MemoryStream? RequestBody { get; set; }
            public string? CacheIdentity { get; set; }
            public bool Started { get; set; }
            public bool Prepared { get; set; }
        }
    }
}

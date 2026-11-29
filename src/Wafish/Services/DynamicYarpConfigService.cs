using Wafish.Models;
using Wafish.Services.ProxyConfigHealth;
using Wafish.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Configuration;

namespace Wafish.Services;

/// <summary>
/// Dynamic YARP config service: add, update, and delete routes and clusters at runtime.
/// Thread-safe with SemaphoreSlim protection. Delegates CRUD to <see cref="IRouteConfigManager"/>
/// and <see cref="IClusterConfigManager"/>, persistence to <see cref="IDynamicConfigPersister"/>,
/// and snapshot publishing to <see cref="IDynamicConfigPublisher"/>.
/// </summary>
public partial class DynamicYarpConfigService : IDynamicYarpConfigService, IHostedService
{
    private readonly ILogger<DynamicYarpConfigService> _logger;
    private readonly SemaphoreSlim _semaphore;

    private readonly DynamicConfigState _state;
    private readonly DynamicConfigPersister _persister;
    private readonly DynamicConfigPublisher _publisher;
    private readonly RouteConfigManager _routeManager;
    private readonly ClusterConfigManager _clusterManager;
    private readonly DeferredConfigChangeAuditLog _auditLog;
    private readonly WafishProxyConfigProvider _configProvider;
    private readonly IGatewaySnapshotCompiler _snapshotCompiler;
    private readonly IGatewaySnapshotPublisher _snapshotPublisher;

    /// <summary>
    /// Creates an instance of <see cref="DynamicYarpConfigService"/> with the supplied inputs.
    /// </summary>
    /// <param name="configProvider">The config provider used for dynamic YARP config.</param>
    /// <param name="snapshots">The snapshots used for dynamic YARP config.</param>
    /// <param name="auditLog">The audit log used for dynamic YARP config.</param>
    /// <param name="loggerFactory">The logger used to record events and failures.</param>
    /// <param name="snapshotCompiler">The snapshot compiler used for dynamic YARP config.</param>
    /// <param name="snapshotPublisher">The snapshot publisher used for dynamic YARP config.</param>
    /// <param name="configValidator">The config validator used for dynamic YARP config.</param>
    /// <param name="errorStore">The error store used for dynamic YARP config.</param>
    public DynamicYarpConfigService(
        WafishProxyConfigProvider configProvider,
        IConfigurationSnapshotRepository snapshots,
        IConfigChangeAuditLog auditLog,
        ILoggerFactory loggerFactory,
        IGatewaySnapshotCompiler snapshotCompiler,
        IGatewaySnapshotPublisher snapshotPublisher,
        IConfigValidator configValidator,
        IProxyConfigErrorStore errorStore)
    {
        _snapshotRepository = snapshots;
        _auditLog = new DeferredConfigChangeAuditLog(auditLog);
        _configProvider = configProvider;
        _snapshotCompiler = snapshotCompiler;
        _snapshotPublisher = snapshotPublisher;
        _logger = loggerFactory.CreateLogger<DynamicYarpConfigService>();
        _semaphore = GatewayPublicationCoordinator.For(snapshotPublisher).Gate;
        _state = new DynamicConfigState
        { LogFailure = (ex, operation) => _logger.LogError(ex, "Configuration update failed during {Operation}", operation) };

        _persister = new DynamicConfigPersister(snapshots);
        _publisher = new DynamicConfigPublisher(
            configProvider,
            snapshotCompiler,
            snapshotPublisher,
            configValidator,
            errorStore,
            loggerFactory.CreateLogger<DynamicConfigPublisher>());

        _routeManager = new RouteConfigManager(_state, _semaphore, _persister, _publisher, _auditLog,
            loggerFactory.CreateLogger<RouteConfigManager>());
        _clusterManager = new ClusterConfigManager(configProvider, _state, _semaphore, _persister, _publisher, _auditLog,
            loggerFactory.CreateLogger<ClusterConfigManager>());

        // Capture static config from the provider's initial snapshot.
        var initialConfig = configProvider.GetConfig();
        _state.StaticRoutes = initialConfig.Routes ?? Array.Empty<RouteConfig>();
        _state.StaticClusters = initialConfig.Clusters ?? Array.Empty<ClusterConfig>();
    }

    #region IHostedService

    /// <summary>
    /// Initializes a new instance of the <see cref="DynamicYarpConfigService"/> class.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the startup.</param>
    async Task IHostedService.StartAsync(CancellationToken cancellationToken) => await LoadDynamicConfigAsync(cancellationToken);

    /// <summary>
    /// Stops the hosted service.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the shutdown.</param>
    Task IHostedService.StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Loads the dynamic configuration from persistence on startup.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    private async Task LoadDynamicConfigAsync(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            _state.Config = await _persister.LoadAsync(cancellationToken);
            _state.PersistedVersion = _state.Version;
            await MarkStaticConfigAsync(cancellationToken);
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Loaded {RouteCount} routes and {ClusterCount} clusters (dynamic + static) on startup",
                    _state.Config.Routes.Count, _state.Config.Clusters.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load dynamic config on startup");
            throw;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Marks static routes and clusters from the appsettings config.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    private async Task MarkStaticConfigAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var config = mutation.Config;
            MigrateRegistrationMetadata(config);
            var thisStartupStaticRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var thisStartupStaticClusters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var route in _state.StaticRoutes)
            {
                thisStartupStaticRoutes.Add(route.RouteId ?? string.Empty);
            }

            // Only remove routes that came from appsettings.json (config source).
            // Routes added via Dashboard/Api (Source="dashboard"/"dynamic") must survive restart.
            config.Routes.RemoveAll(r =>
                r.Source == "config" && !thisStartupStaticRoutes.Contains(r.Config.RouteId ?? string.Empty));

            foreach (var route in _state.StaticRoutes)
            {
                var routeId = route.RouteId ?? string.Empty;
                _state.StaticRouteIds.Add(routeId);
                var normalizedRoute = route.Order == null ? route with { Order = int.MaxValue } : route;
                var existing = config.Routes.FirstOrDefault(r =>
                    string.Equals(r.Config.RouteId, routeId, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    config.Routes.Add(new DynamicRouteConfig { Config = normalizedRoute, ClusterUid = DynamicConfigState.ResolveClusterUid(config, route.ClusterId ?? string.Empty), Source = "config", CreatedAt = DateTime.Now, CreatedBy = "appsettings.json" });
                }
                else
                {
                    existing.Config = normalizedRoute;
                    existing.ClusterUid = DynamicConfigState.ResolveClusterUid(config, route.ClusterId ?? string.Empty);
                }
            }

            foreach (var cluster in _state.StaticClusters)
            {
                thisStartupStaticClusters.Add(cluster.ClusterId ?? string.Empty);
            }

            // Only remove clusters that came from appsettings.json (config source).
            config.Clusters.RemoveAll(c =>
                c.Source == "config" && !thisStartupStaticClusters.Contains(c.Config.ClusterId ?? string.Empty));

            foreach (var cluster in _state.StaticClusters)
            {
                var clusterId = cluster.ClusterId ?? string.Empty;
                _state.StaticClusterIds.Add(clusterId);
                var existing = config.Clusters.FirstOrDefault(c =>
                    string.Equals(c.Config.ClusterId, clusterId, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    config.Clusters.Add(new DynamicClusterConfig { Config = cluster, Source = "config", CreatedAt = DateTime.Now, CreatedBy = "appsettings.json" });
                }
                else
                {
                    existing.Config = cluster;
                }
            }

            var result = await mutation.CommitAsync("MarkStaticConfig");
            if (!result.Success)
            {
                throw new ConfigurationUpdateException(result);
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("Synced {TotalRoutes} routes and {TotalClusters} clusters. Static route IDs: [{StaticRoutes}], Static cluster IDs: [{StaticClusters}]",
                    config.Routes.Count, config.Clusters.Count, string.Join(", ", _state.StaticRouteIds), string.Join(", ", _state.StaticClusterIds));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to mark static config");
            throw;
        }
    }

    #endregion

    #region IDynamicYarpConfigService delegation

    /// <inheritdoc />
    public IReadOnlyList<RouteConfig> GetRoutes() => _routeManager.GetRoutes();

    /// <inheritdoc/>
    public IReadOnlyList<ClusterConfig> GetClusters() => _clusterManager.GetClusters();

    /// <inheritdoc/>
    public ClusterConfig? GetCluster(string clusterId) => _clusterManager.GetCluster(clusterId);

    /// <inheritdoc/>
    public GatewayDynamicConfig? GetDynamicConfig() => DynamicConfigState.Clone(_state.Config);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddRoute(RegisterRouteRequest request, string source = "dynamic", string? createdBy = null)
        => TryAddRoute(request, source, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddRoute(RegisterRouteRequest request, string source, string? createdBy, CancellationToken cancellationToken)
        => _routeManager.TryAddRoute(request, source, createdBy, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddRouteConfig(RouteConfig route, string source = "dashboard", string? createdBy = "dashboard-user")
        => TryAddRouteConfig(route, source, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddRouteConfig(RouteConfig route, string source, string? createdBy, CancellationToken cancellationToken)
        => _routeManager.TryAddRouteConfig(route, source, createdBy, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRemoveRoute(string routeName, string? clientIp = null, bool removeOrphanedCluster = true)
        => TryRemoveRoute(routeName, clientIp, removeOrphanedCluster, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRemoveRoute(string routeName, string? clientIp, bool removeOrphanedCluster, CancellationToken cancellationToken)
        => _routeManager.TryRemoveRoute(routeName, clientIp, removeOrphanedCluster, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRenameRoute(string oldRouteId, string newRouteId, RegisterRouteRequest request, string source = "dashboard", string? createdBy = "dashboard-user")
        => TryRenameRoute(oldRouteId, newRouteId, request, source, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRenameRoute(string oldRouteId, string newRouteId, RegisterRouteRequest request, string source, string? createdBy, CancellationToken cancellationToken)
        => _routeManager.TryRenameRoute(oldRouteId, newRouteId, request, source, createdBy, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TrySetRouteEnabled(string routeId, bool enabled, string? createdBy = "dashboard-user")
        => TrySetRouteEnabled(routeId, enabled, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TrySetRouteEnabled(string routeId, bool enabled, string? createdBy, CancellationToken cancellationToken)
        => _routeManager.TrySetRouteEnabled(routeId, enabled, createdBy, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddClusterConfig(ClusterConfig cluster, string source = "dashboard", string? createdBy = "dashboard-user")
        => TryAddClusterConfig(cluster, source, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddClusterConfig(ClusterConfig cluster, string source, string? createdBy, CancellationToken cancellationToken)
        => _clusterManager.TryAddClusterConfig(cluster, source, createdBy, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddCluster(string clusterId, Dictionary<string, string> destinations,
        string? loadBalancingPolicy = null, Models.HealthCheckConfig? healthCheck = null, string source = "dynamic", string? createdBy = null,
        Dictionary<string, string>? metadata = null)
        => TryAddCluster(clusterId, destinations, loadBalancingPolicy, healthCheck, source, createdBy, metadata, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddCluster(string clusterId, Dictionary<string, string> destinations,
        string? loadBalancingPolicy, Models.HealthCheckConfig? healthCheck, string source, string? createdBy,
        Dictionary<string, string>? metadata, CancellationToken cancellationToken)
        => _clusterManager.TryAddCluster(clusterId, destinations, loadBalancingPolicy, healthCheck, source, createdBy, metadata, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddCluster(CreateClusterRequest request, string source = "dynamic", string? createdBy = null)
        => TryAddCluster(request, source, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryAddCluster(CreateClusterRequest request, string source, string? createdBy, CancellationToken cancellationToken)
        => _clusterManager.TryAddCluster(request, source, createdBy, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryUpdateCluster(string clusterId, UpdateClusterRequest request)
        => TryUpdateCluster(clusterId, request, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryUpdateCluster(string clusterId, UpdateClusterRequest request, CancellationToken cancellationToken)
        => _clusterManager.TryUpdateCluster(clusterId, request, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRemoveCluster(string clusterId)
        => TryRemoveCluster(clusterId, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRemoveCluster(string clusterId, CancellationToken cancellationToken)
        => _clusterManager.TryRemoveCluster(clusterId, cancellationToken);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRenameCluster(string oldClusterId, string newClusterId,
        Dictionary<string, string> destinations, string? loadBalancingPolicy = null,
        Models.HealthCheckConfig? healthCheck = null, string source = "dashboard", string? createdBy = "dashboard-user")
        => TryRenameCluster(oldClusterId, newClusterId, destinations, loadBalancingPolicy, healthCheck, source, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public Task<RouteOperationResult> TryRenameCluster(string oldClusterId, string newClusterId,
        Dictionary<string, string> destinations, string? loadBalancingPolicy,
        Models.HealthCheckConfig? healthCheck, string source, string? createdBy, CancellationToken cancellationToken)
        => _clusterManager.TryRenameCluster(oldClusterId, newClusterId, destinations, loadBalancingPolicy, healthCheck, source, createdBy, cancellationToken);

    #endregion

    #region RefreshConfig / SaveDynamicConfig

    /// <inheritdoc/>
    public void RefreshConfig() => RefreshConfigAsync().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public async Task RefreshConfigAsync(CancellationToken cancellationToken = default)
    {
        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await _publisher.PublishAsync(_state.Config, _state.Version, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Reload committed storage after an activation failure, then publish under exclusive ownership.
    /// </summary>
    public Task ReconcileAsync()
        => ReconcileAsync(CancellationToken.None);

    /// <summary>
    /// Attempts to make the active gateway configuration match the stored revision after an activation failure.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            var stored = await _persister.LoadAsync(cancellationToken);
            (await _publisher.PrepareAsync(stored, stored.Version, cancellationToken).ConfigureAwait(false))();
            _state.Config = stored;
            _state.PersistedVersion = stored.Version;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <inheritdoc/>
    public Task SaveDynamicConfig()
        => SaveDynamicConfig(CancellationToken.None);

    /// <inheritdoc/>
    public async Task SaveDynamicConfig(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var result = await mutation.CommitAsync("SaveDynamicConfig");
            if (!result.Success)
            {
                throw new ConfigurationUpdateException(result);
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    #endregion

    #region ImportBatchAsync

    /// <summary>
    /// Batch add-or-update clusters and routes under a single lock with one
    /// version bump, one publish, and one persistence pass.
    /// </summary>
    /// <param name="clusters">The clusters used for dynamic YARP config.</param>
    /// <param name="routes">The routes used for dynamic YARP config.</param>
    /// <param name="source">The source used for dynamic YARP config.</param>
    /// <param name="createdBy">The created by used for dynamic YARP config.</param>
    /// <param name="routeActivation">The optional route activation for this operation.</param>
    public Task<RouteOperationResult> ImportBatchAsync(
        IReadOnlyList<ClusterConfig> clusters, IReadOnlyList<RouteConfig> routes,
        string source = "import", string? createdBy = "dashboard-user", IReadOnlyDictionary<string, bool>? routeActivation = null)
        => ImportBatchAsync(clusters, routes, source, createdBy, routeActivation, CancellationToken.None);

    /// <inheritdoc/>
    public async Task<RouteOperationResult> ImportBatchAsync(
        IReadOnlyList<ClusterConfig> clusters, IReadOnlyList<RouteConfig> routes,
        string source, string? createdBy, IReadOnlyDictionary<string, bool>? routeActivation, CancellationToken cancellationToken)
    {
        if (clusters.Count == 0 && routes.Count == 0)
        {
            return new RouteOperationResult(true, "Nothing to import");
        }

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var config = mutation.Config;

            if (source == "grpc" && config.Clusters.Any(c => c.Config.Destinations?.Values.Any(HasLease) == true &&
                (clusters.Any(candidate => string.Equals(candidate.ClusterId, c.Config.ClusterId, StringComparison.OrdinalIgnoreCase)) ||
                 config.Routes.Any(r => r.Config.ClusterId == c.Config.ClusterId && routes.Any(candidate => candidate.RouteId == r.Config.RouteId)))))
            {
                return new(false, "Leased registrations require instance ownership.");
            }

            var clusterMap = config.Clusters.ToDictionary(
                c => c.Config.ClusterId ?? string.Empty, c => c, StringComparer.OrdinalIgnoreCase);

            foreach (var cluster in clusters)
            {
                var id = cluster.ClusterId ?? string.Empty;
                if (clusterMap.TryGetValue(id, out var existing))
                {
                    existing.Config = cluster;
                }
                else
                {
                    var dc = new DynamicClusterConfig
                    { Config = cluster, Source = source, CreatedAt = DateTime.Now, CreatedBy = createdBy };
                    config.Clusters.Add(dc);
                    clusterMap[id] = dc;
                }
            }

            var routeMap = config.Routes.ToDictionary(
                r => r.Config.RouteId ?? string.Empty, r => r, StringComparer.OrdinalIgnoreCase);

            foreach (var route in routes)
            {
                var normalized = route.Order == null ? route with { Order = int.MaxValue } : route;
                var id = normalized.RouteId ?? string.Empty;
                if (routeMap.TryGetValue(id, out var existing))
                {
                    existing.Config = normalized;
                    existing.ClusterUid = DynamicConfigState.ResolveClusterUid(config, normalized.ClusterId);
                }
                else
                {
                    var dr = new DynamicRouteConfig
                    {
                        Config = normalized,
                        ClusterUid = DynamicConfigState.ResolveClusterUid(config, normalized.ClusterId),
                        Source = source,
                        CreatedAt = DateTime.Now,
                        CreatedBy = createdBy
                    };
                    config.Routes.Add(dr);
                    routeMap[id] = dr;
                }
            }

            if (routeActivation != null)
            {
                foreach (var imported in routes)
                {
                    if (routeActivation.TryGetValue(imported.RouteId, out var enabled))
                    {
                        routeMap[imported.RouteId].Enabled = enabled;
                    }
                }
            }

            // Normalize comma-delimited transform values (same as single-route add).
            for (var ri = 0; ri < config.Routes.Count; ri++)
            {
                config.Routes[ri].Config = DynamicYarpConfigHelpers.NormalizeTransforms(config.Routes[ri].Config);
            }

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Batch import applied: {Clusters} cluster(s), {Routes} route(s)",
                    clusters.Count, routes.Count);
            }
            _auditLog.RecordSuccess("ImportConfig", "full config", createdBy, null, null,
                new { clusters = clusters.Count, routes = routes.Count });
            return await mutation.CommitAsync("ImportBatchAsync", "full config",
                $"Imported {clusters.Count} cluster(s), {routes.Count} route(s)");
        }
        finally
        {
            _semaphore.Release();
        }
    }

    #endregion

    #region Batch delete / enable (atomic, single lock+persist+publish)

    /// <inheritdoc />
    public Task<BatchOperationResult> BatchDeleteClustersAsync(
        IReadOnlyList<string> clusterIds, string? createdBy = "dashboard-user")
        => BatchDeleteClustersAsync(clusterIds, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public async Task<BatchOperationResult> BatchDeleteClustersAsync(
        IReadOnlyList<string> clusterIds, string? createdBy, CancellationToken cancellationToken)
    {
        if (clusterIds == null || clusterIds.Count == 0)
        {
            return BatchOperationResult.From(Array.Empty<BatchItemResult>(), "No clusters to delete");
        }

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var config = mutation.Config;

            var items = new List<BatchItemResult>(clusterIds.Count);
            var deletedClusters = new List<DynamicClusterConfig>();
            // Pre-resolve route-cluster reference counts so each cluster's
            // decision is independent: referenced → fail, else delete.
            var referencedClusterIds = new HashSet<string>(
                config.Routes
                    .Where(r => !string.IsNullOrWhiteSpace(r.Config.ClusterId))
                    .Select(r => r.Config.ClusterId!),
                StringComparer.OrdinalIgnoreCase);

            foreach (var rawId in clusterIds)
            {
                var id = rawId ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id))
                {
                    items.Add(new BatchItemResult(id, false, "Cluster ID cannot be empty"));
                    continue;
                }

                if (referencedClusterIds.Contains(id))
                {
                    _auditLog.RecordFailure("RemoveCluster", id, "Cluster is referenced by route(s)");
                    items.Add(new BatchItemResult(id, false, "Cluster is referenced by route(s); delete routes first"));
                    continue;
                }

                var cluster = config.Clusters.FirstOrDefault(c =>
                    string.Equals(c.Config.ClusterId, id, StringComparison.OrdinalIgnoreCase));
                if (cluster == null)
                {
                    items.Add(new BatchItemResult(id, false, "Cluster not found"));
                    continue;
                }

                config.Clusters.Remove(cluster);
                deletedClusters.Add(cluster);
                _auditLog.RecordSuccess("RemoveCluster", id, createdBy, null, null,
                    new { destinations = cluster.Config.Destinations?.Count });
                items.Add(new BatchItemResult(id, true, $"Cluster '{id}' deleted"));
            }

            if (deletedClusters.Count > 0)
            {
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Batch deleted {Count} cluster(s)", deletedClusters.Count);
                }
                var result = await mutation.CommitAsync("BatchDeleteClusters");
                return BatchOperationResult.From(items, result);
            }

            return BatchOperationResult.From(items, "Batch delete clusters");
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <inheritdoc />
    public Task<BatchOperationResult> BatchDeleteRoutesAsync(
        IReadOnlyList<string> routeIds, bool removeOrphanedClusters = false,
        string? createdBy = "dashboard-user")
        => BatchDeleteRoutesAsync(routeIds, removeOrphanedClusters, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public async Task<BatchOperationResult> BatchDeleteRoutesAsync(
        IReadOnlyList<string> routeIds, bool removeOrphanedClusters,
        string? createdBy, CancellationToken cancellationToken)
    {
        if (routeIds == null || routeIds.Count == 0)
        {
            return BatchOperationResult.From(Array.Empty<BatchItemResult>(), "No routes to delete");
        }

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var config = mutation.Config;

            var items = new List<BatchItemResult>(routeIds.Count);
            var removedClusterIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rawId in routeIds)
            {
                var id = rawId ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id))
                {
                    items.Add(new BatchItemResult(id, false, "Route ID cannot be empty"));
                    continue;
                }

                var route = config.Routes.FirstOrDefault(r =>
                    string.Equals(r.Config.RouteId, id, StringComparison.OrdinalIgnoreCase));
                if (route == null)
                {
                    items.Add(new BatchItemResult(id, false, "Route not found"));
                    continue;
                }

                var clusterId = route.Config.ClusterId ?? string.Empty;
                config.Routes.Remove(route);
                _auditLog.RecordSuccess("RemoveRoute", id, createdBy, null, null,
                    new { clusterId });
                items.Add(new BatchItemResult(id, true, $"Route '{id}' deleted"));

                if (!string.IsNullOrWhiteSpace(clusterId))
                {
                    removedClusterIds.Add(clusterId);
                }
            }

            // Optional: clean up clusters left orphaned by the deleted routes.
            if (removeOrphanedClusters && removedClusterIds.Count > 0)
            {
                var survivors = config.Routes.Where(r => !string.IsNullOrWhiteSpace(r.Config.ClusterId))
                    .Select(r => r.Config.ClusterId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var orphaned = removedClusterIds
                    .Where(cid => !survivors.Contains(cid))
                    .Select(cid => config.Clusters.FirstOrDefault(c =>
                        string.Equals(c.Config.ClusterId, cid, StringComparison.OrdinalIgnoreCase)))
                    .Where(c => c != null)
                    .ToList();

                foreach (var orphan in orphaned)
                {
                    var cid = orphan!.Config.ClusterId ?? string.Empty;
                    config.Clusters.Remove(orphan);
                    _auditLog.RecordSuccess("RemoveCluster", cid, createdBy, null, null,
                        new { reason = "orphaned-after-batch-route-delete" });
                }
            }

            if (items.Any(x => x.Success))
            {
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Batch deleted {Count} route(s) (orphan cleanup: {Cleanup})",
                        items.Count(x => x.Success), removeOrphanedClusters);
                }
                var result = await mutation.CommitAsync("BatchDeleteRoutes");
                return BatchOperationResult.From(items, result);
            }

            return BatchOperationResult.From(items, "Batch delete routes");
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <inheritdoc />
    public Task<BatchOperationResult> BatchSetRoutesEnabledAsync(
        IReadOnlyList<string> routeIds, bool enabled, string? createdBy = "dashboard-user")
        => BatchSetRoutesEnabledAsync(routeIds, enabled, createdBy, CancellationToken.None);

    /// <inheritdoc/>
    public async Task<BatchOperationResult> BatchSetRoutesEnabledAsync(
        IReadOnlyList<string> routeIds, bool enabled, string? createdBy, CancellationToken cancellationToken)
    {
        if (routeIds == null || routeIds.Count == 0)
        {
            return BatchOperationResult.From(Array.Empty<BatchItemResult>(), "No routes to update");
        }

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var config = mutation.Config;

            var items = new List<BatchItemResult>(routeIds.Count);
            var action = enabled ? "enabled" : "disabled";

            foreach (var rawId in routeIds)
            {
                var id = rawId ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id))
                {
                    items.Add(new BatchItemResult(id, false, "Route ID cannot be empty"));
                    continue;
                }

                var route = config.Routes.FirstOrDefault(r =>
                    string.Equals(r.Config.RouteId, id, StringComparison.OrdinalIgnoreCase));
                if (route == null)
                {
                    items.Add(new BatchItemResult(id, false, "Route not found"));
                    continue;
                }

                if (route.Enabled == enabled)
                {
                    items.Add(new BatchItemResult(id, true, $"Route '{id}' already {action}"));
                    continue;
                }

                route.Enabled = enabled;
                _auditLog.RecordSuccess("SetRouteEnabled", id, createdBy, null, null,
                    new { enabled });
                items.Add(new BatchItemResult(id, true, $"Route '{id}' {action}"));
            }

            var changed = items.Count(x => x.Success);
            if (changed > 0)
            {
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Batch {Action} {Count} route(s)", action, changed);
                }
                var result = await mutation.CommitAsync("BatchSetRoutesEnabled");
                return BatchOperationResult.From(items, result);
            }

            return BatchOperationResult.From(items, $"Batch {action} routes");
        }
        finally
        {
            _semaphore.Release();
        }
    }

    #endregion

    #region ReplaceAllConfig

    /// <summary>
    /// Replaces all routes and clusters in the configuration.
    /// </summary>
    /// <param name="newRoutes">The new routes.</param>
    /// <param name="newClusters">The new clusters.</param>
    /// <param name="source">The source.</param>
    /// <param name="createdBy">The created by.</param>
    /// <param name="routeActivation">Optional activation state restored with the configuration transaction.</param>
    /// <returns>A Task.</returns>
    public Task ReplaceAllConfig(IReadOnlyList<RouteConfig> newRoutes, IReadOnlyList<ClusterConfig> newClusters,
        string source = "rollback", string? createdBy = "dashboard-user", IReadOnlyDictionary<string, bool>? routeActivation = null)
        => ReplaceAllConfig(newRoutes, newClusters, source, createdBy, routeActivation, CancellationToken.None);

    /// <inheritdoc/>
    public async Task ReplaceAllConfig(IReadOnlyList<RouteConfig> newRoutes, IReadOnlyList<ClusterConfig> newClusters,
        string source, string? createdBy, IReadOnlyDictionary<string, bool>? routeActivation, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            using var mutation = BeginMutation(cancellationToken);
            var config = mutation.Config;
            var existingClusters = config.Clusters.ToDictionary(c => c.Config.ClusterId ?? string.Empty, c => c, StringComparer.OrdinalIgnoreCase);
            var existingRoutes = config.Routes.ToDictionary(r => r.Config.RouteId ?? string.Empty, r => r, StringComparer.OrdinalIgnoreCase);
            config.Routes.Clear();
            config.Clusters.Clear();

            foreach (var cluster in newClusters)
            {
                if (existingClusters.TryGetValue(cluster.ClusterId ?? string.Empty, out var ec))
                {
                    ec.Config = cluster;
                    config.Clusters.Add(ec);
                }
                else
                {
                    config.Clusters.Add(new DynamicClusterConfig { Config = cluster, Source = source, CreatedAt = DateTime.Now, CreatedBy = createdBy });
                }
            }

            foreach (var route in newRoutes)
            {
                var nr = route.Order == null ? route with { Order = int.MaxValue } : route;
                if (existingRoutes.TryGetValue(route.RouteId ?? string.Empty, out var er))
                {
                    er.Config = nr;
                    er.ClusterUid = DynamicConfigState.ResolveClusterUid(config, route.ClusterId);
                    config.Routes.Add(er);
                }
                else
                {
                    config.Routes.Add(new DynamicRouteConfig { Config = nr, ClusterUid = DynamicConfigState.ResolveClusterUid(config, route.ClusterId), Source = source, CreatedAt = DateTime.Now, CreatedBy = createdBy });
                }
            }

            if (routeActivation != null)
            {
                foreach (var route in config.Routes)
                {
                    if (routeActivation.TryGetValue(route.Config.RouteId, out var enabled))
                    {
                        route.Enabled = enabled;
                    }
                }
            }

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Configuration replaced: {Routes} routes, {Clusters} clusters", newRoutes.Count, newClusters.Count);
            }
            _auditLog.RecordSuccess("RollbackConfig", "full config", createdBy, null, null, new { routeCount = newRoutes.Count, clusterCount = newClusters.Count });
            var result = await mutation.CommitAsync("ReplaceAllConfig", "full config");
            if (!result.Success)
            {
                throw new ConfigurationUpdateException(result);
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    #endregion

    /// <summary>
    /// Starts a scope for mutation.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    private ConfigurationMutation BeginMutation(CancellationToken cancellationToken = default) => new(_state, _persister, _publisher, _auditLog, cancellationToken);

    #region Heartbeat

    /// <summary>
    /// Updates the heartbeat timestamp for a route's cluster.
    /// </summary>
    /// <param name="routeName">The route name.</param>
    /// <param name="clientIp">The client IP.</param>
    /// <returns>True if the heartbeat was updated.</returns>
    public bool UpdateHeartbeat(string routeName, string? clientIp = null)
    {
        _semaphore.Wait();

        try
        {
            _state.EnsureInitialized();
            var config = DynamicConfigState.Clone(_state.Config);
            var route = config.Routes.FirstOrDefault(r => (r.Config.RouteId ?? string.Empty).Equals(routeName, StringComparison.OrdinalIgnoreCase));
            if (route == null)
            {
                return false;
            }

            var cluster = config.Clusters.FirstOrDefault(c => (c.Config.ClusterId ?? string.Empty).Equals(route.Config.ClusterId ?? string.Empty, StringComparison.OrdinalIgnoreCase));
            if (cluster != null)
            {
                cluster.LastHeartbeat = DateTime.Now;
                _state.Config = config;
                return true;
            }

            return false;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    #endregion
}

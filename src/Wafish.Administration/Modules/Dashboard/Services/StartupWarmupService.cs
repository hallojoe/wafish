using System.Diagnostics;
using Wafish.Dashboard.Modules.GatewayConfig.Services;
using Wafish.Plugin.ProxyLog.Services;
using Wafish.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Wafish.Dashboard.Modules.Dashboard.Services;

/// <summary>
/// Warmup service that runs during application startup to eliminate cold-start latency.
/// Initializes: repositories (SQLite tables via lazy-init), MemoryCache entries, route/cluster query results,
/// and any other lazily-initialized resources.
/// </summary>
public sealed class StartupWarmupService : IHostedService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<StartupWarmupService> _logger;

    /// <summary>
    /// Creates an instance of <see cref="StartupWarmupService"/> with the supplied inputs.
    /// </summary>
    /// <param name="serviceProvider">The service provider used to resolve dependencies.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public StartupWarmupService(IServiceProvider serviceProvider, ILogger<StartupWarmupService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    /// <summary>
    /// Runs all warmup tasks in parallel to eliminate cold-start latency.
    /// </summary>
    /// <param name="ct">A token that cancels the startup.</param>
    public async Task StartAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var tasks = new List<Task>(3);

        tasks.Add(WarmupRepositoryAsync(ct));
        tasks.Add(WarmupQueryCacheAsync(ct));
        tasks.Add(WarmupProxyLogStoreAsync(ct));

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Some warmup tasks failed - application will continue");
        }

        sw.Stop();
        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Application warmup completed in {ElapsedMs}ms", sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Stops the warmup service (no-op).
    /// </summary>
    /// <param name="ct">A token that cancels the shutdown.</param>
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// Prepares repository before it serves normal requests.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    private async Task WarmupRepositoryAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();

            // Trigger lazy initialization for key repositories (table creation happens on first query)
            var routeRepo = scope.ServiceProvider.GetRequiredService<IRouteRepository>();
            var clusterRepo = scope.ServiceProvider.GetRequiredService<IClusterRepository>();
            var historyRepo = scope.ServiceProvider.GetRequiredService<IConfigHistoryRepository>();
            var auditRepo = scope.ServiceProvider.GetRequiredService<IAuditLogRepository>();

            await Task.WhenAll(
                routeRepo.GetAllRoutesAsync(ct),
                clusterRepo.GetAllClustersAsync(ct),
                historyRepo.GetConfigHistoryListAsync(1, ct),
                auditRepo.GetAuditLogsAsync(1, ct)
            );
            _logger.LogDebug("Repository warmup done");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Repository warmup failed");
        }
    }

    /// <summary>
    /// Warms up dashboard query cache entries.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    private async Task WarmupQueryCacheAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var routeQuery = scope.ServiceProvider.GetService<IDashboardRouteQueryService>();
            var clusterQuery = scope.ServiceProvider.GetService<IDashboardClusterQueryService>();

            await Task.WhenAll(
                Task.Run(() => _ = routeQuery?.GetRoutes(), ct),
                Task.Run(() => _ = clusterQuery?.GetClusters(), ct)
            );

            _logger.LogDebug("Query cache warmup done");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Query cache warmup failed");
        }
    }

    /// <summary>
    /// Prepares proxy log store before it serves normal requests.
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    private async Task WarmupProxyLogStoreAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var logStore = scope.ServiceProvider.GetService<IProxyLogStore>();

            if (logStore != null)
            {
                var snapshot = logStore.GetRecent(10);
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("ProxyLogStore warmup done ({Count} entries)", snapshot.Entries.Count);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ProxyLogStore warmup failed");
        }
    }
}

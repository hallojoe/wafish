using System.Text.Json;
using Wafish.Dashboard.Infrastructure.State;
using Wafish.Dashboard.Modules.GatewayConfig.Models;
using Wafish.Models;
using Wafish.Services;
using Wafish.Storage;
using Wafish.Storage.Entities;
using Microsoft.Extensions.Logging;
using Wafish.Infrastructure.State;

namespace Wafish.Dashboard.Modules.GatewayConfig.Services;

/// <summary>
/// Provides the gateway identity used in configuration snapshots.
/// </summary>
public interface IGatewayIdentityService
{
    /// <summary>
    /// Handles rename cluster.
    /// </summary>
    /// <param name="oldClusterId">The old cluster ID used for gateway identity.</param>
    /// <param name="newClusterId">The new cluster ID used for gateway identity.</param>
    /// <param name="destinations">The destinations used for gateway identity.</param>
    /// <param name="loadBalancingPolicy">The optional load balancing policy for this operation.</param>
    /// <param name="healthCheck">The optional health check for this operation.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    /// <param name="operatorName">The operator name used for gateway identity.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task<RouteOperationResult> RenameClusterAsync(
        string oldClusterId,
        string newClusterId,
        Dictionary<string, string> destinations,
        string? loadBalancingPolicy = null,
        HealthCheckConfig? healthCheck = null,
        string? clientIp = null,
        string? operatorName = "dashboard-user",
        CancellationToken ct = default);

    /// <summary>
    /// Handles rename route.
    /// </summary>
    /// <param name="oldRouteId">The old route ID used for gateway identity.</param>
    /// <param name="newRouteId">The new route ID used for gateway identity.</param>
    /// <param name="request">The request used for gateway identity.</param>
    /// <param name="clientIp">The optional client IP for this operation.</param>
    /// <param name="operatorName">The operator name used for gateway identity.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task<RouteOperationResult> RenameRouteAsync(
        string oldRouteId,
        string newRouteId,
        RegisterRouteRequest request,
        string? clientIp = null,
        string? operatorName = "dashboard-user",
        CancellationToken ct = default);

    /// <summary>
    /// Handles after cluster renamed.
    /// </summary>
    /// <param name="oldClusterId">The old cluster ID used for gateway identity.</param>
    /// <param name="newClusterId">The new cluster ID used for gateway identity.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task AfterClusterRenamedAsync(string oldClusterId, string newClusterId, CancellationToken ct = default);

    /// <summary>
    /// Handles after route renamed.
    /// </summary>
    /// <param name="oldRouteId">The old route ID used for gateway identity.</param>
    /// <param name="newRouteId">The new route ID used for gateway identity.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task AfterRouteRenamedAsync(string oldRouteId, string newRouteId, CancellationToken ct = default);
}

/// <summary>
/// Transitional identity service for key rename operations.
/// Long term this becomes the single entry point for UID/key rename operations.
/// </summary>
public sealed class GatewayIdentityService : IGatewayIdentityService
{
    private readonly IPluginConfigurationRepository _pluginConfigurationRepository;
    private readonly IConfigPersistenceService _persistenceService;
    private readonly IDynamicYarpConfigService _dynamicConfig;
    private readonly ICircuitStateStore _circuitStore;
    private readonly ILogger<GatewayIdentityService> _logger;
    private readonly SemaphoreSlim _renameLock = new(1, 1);

    /// <summary>
    /// Creates an instance of <see cref="GatewayIdentityService"/> with the supplied inputs.
    /// </summary>
    /// <param name="pluginConfigurationRepository">The plugin configuration repository used for gateway identity.</param>
    /// <param name="persistenceService">The persistence service used for gateway identity.</param>
    /// <param name="dynamicConfig">The dynamic config used for gateway identity.</param>
    /// <param name="circuitStore">The circuit store used for gateway identity.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public GatewayIdentityService(
        IPluginConfigurationRepository pluginConfigurationRepository,
        IConfigPersistenceService persistenceService,
        IDynamicYarpConfigService dynamicConfig,
        ICircuitStateStore circuitStore,
        ILogger<GatewayIdentityService> logger)
    {
        _pluginConfigurationRepository = pluginConfigurationRepository;
        _persistenceService = persistenceService;
        _dynamicConfig = dynamicConfig;
        _circuitStore = circuitStore;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<RouteOperationResult> RenameClusterAsync(
        string oldClusterId,
        string newClusterId,
        Dictionary<string, string> destinations,
        string? loadBalancingPolicy = null,
        HealthCheckConfig? healthCheck = null,
        string? clientIp = null,
        string? operatorName = "dashboard-user",
        CancellationToken ct = default)
    {
        await _renameLock.WaitAsync(ct);
        ConfigSnapshot? rollbackSnapshot = null;

        try
        {
            rollbackSnapshot = await _persistenceService.SaveSnapshotAsync(
                $"Before cluster '{oldClusterId}' renamed to '{newClusterId}' via dashboard",
                clientIp);

            var result = await _dynamicConfig.TryRenameCluster(
                oldClusterId,
                newClusterId,
                destinations,
                loadBalancingPolicy,
                healthCheck,
                source: "dashboard",
                createdBy: operatorName);

            if (!result.Success)
            {
                return result;
            }

            await AfterClusterRenamedAsync(oldClusterId, newClusterId, ct);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cluster rename failed: {OldClusterId} -> {NewClusterId}", oldClusterId, newClusterId);
            return new RouteOperationResult(false, "Cluster rename failed. Inspect the configuration before retrying.") { Status = ConfigurationUpdateStatus.StorageFailed };
        }
        finally
        {
            _renameLock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<RouteOperationResult> RenameRouteAsync(
        string oldRouteId,
        string newRouteId,
        RegisterRouteRequest request,
        string? clientIp = null,
        string? operatorName = "dashboard-user",
        CancellationToken ct = default)
    {
        await _renameLock.WaitAsync(ct);
        ConfigSnapshot? rollbackSnapshot = null;

        try
        {
            rollbackSnapshot = await _persistenceService.SaveSnapshotAsync(
                $"Before route '{oldRouteId}' renamed to '{newRouteId}' via dashboard",
                clientIp);

            var result = await _dynamicConfig.TryRenameRoute(
                oldRouteId,
                newRouteId,
                request,
                source: "dashboard",
                createdBy: operatorName);

            if (!result.Success)
            {
                return result;
            }

            await AfterRouteRenamedAsync(oldRouteId, newRouteId, ct);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Route rename failed: {OldRouteId} -> {NewRouteId}", oldRouteId, newRouteId);
            return new RouteOperationResult(false, "Route rename failed. Inspect the configuration before retrying.") { Status = ConfigurationUpdateStatus.StorageFailed };
        }
        finally
        {
            _renameLock.Release();
        }
    }

    /// <inheritdoc/>
    public Task AfterClusterRenamedAsync(string oldClusterId, string newClusterId, CancellationToken ct = default)
    {
        // Binding identities were updated in the configuration transaction.
        _circuitStore.RenameClusterKey(oldClusterId, newClusterId);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task AfterRouteRenamedAsync(string oldRouteId, string newRouteId, CancellationToken ct = default)
        => Task.CompletedTask;
}

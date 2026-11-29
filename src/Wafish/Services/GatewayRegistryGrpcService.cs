using GatewayGrpc = Wafish.GatewayRegistry.GatewayRegistry;
using Wafish.GatewayRegistry;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace Wafish.Services;

/// <summary>
/// Exposes service registration and heartbeat operations through the gRPC gateway contract.
/// </summary>
public class GatewayRegistryGrpcService : GatewayGrpc.GatewayRegistryBase
{
    private readonly DynamicYarpConfigService _dynamicConfigService;
    private readonly ILogger<GatewayRegistryGrpcService> _logger;

    /// <summary>
    /// Creates an instance of <see cref="GatewayRegistryGrpcService"/> with the supplied inputs.
    /// </summary>
    /// <param name="dynamicConfigService">The dynamic config service used for gateway registry gRPC.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    public GatewayRegistryGrpcService(
        DynamicYarpConfigService dynamicConfigService,
        ILogger<GatewayRegistryGrpcService> logger)
    {
        _dynamicConfigService = dynamicConfigService;
        _logger = logger;
    }

    /// <summary>
    /// Maps lease to the form expected by the caller.
    /// </summary>
    /// <param name="lease">The lease used for gateway registry gRPC.</param>
    private static RegistrationLease? MapLease(InstanceRegistrationLease? lease) => lease is null ? null : new()
    { ExpiresAt = lease.ExpiresAt.ToUnixTimeMilliseconds(), RenewalSeconds = lease.RenewalSeconds, GraceSeconds = lease.GraceSeconds, Draining = lease.Draining };

    /// <summary>
    /// Returns capabilities for the current operation.
    /// </summary>
    /// <param name="request">The request used for gateway registry gRPC.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    public override Task<CapabilitiesResponse> GetCapabilities(CapabilitiesRequest request, ServerCallContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CapabilitiesResponse
        {
            ProtocolVersion = 1,
            Capabilities = { "instance-registration", "instance-destination-update", "expected-version", "mutation-outcomes", "instance-leases", "instance-draining" }
        });
    }

    /// <summary>
    /// Registers service so callers can use it.
    /// </summary>
    /// <param name="request">The request used for gateway registry gRPC.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    public override async Task<RegisterServiceResponse> RegisterService(RegisterServiceRequest request, ServerCallContext context)
    {
        try
        {
            return await RegisterServiceInternalAsync(request, context);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "gRPC RegisterService unhandled exception for ServiceId={ServiceId}", request?.ServiceId);
            throw new RpcException(new Status(StatusCode.Internal, "Registration failed. Inspect the gateway before retrying."));
        }
    }

    /// <summary>
    /// Registers service internal so callers can use it.
    /// </summary>
    /// <param name="request">The request used for gateway registry gRPC.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    private async Task<RegisterServiceResponse> RegisterServiceInternalAsync(RegisterServiceRequest request, ServerCallContext context)
    {
        if (request.Destinations.Count == 0 || request.Destinations.All(d => string.IsNullOrWhiteSpace(d.Address)))
        {
            return new RegisterServiceResponse
            {
                Success = false,
                Status = "ValidationRejected",
                Message = "At least one valid destination address is required"
            };
        }

        GrpcGatewayRegistryMapper.LogUnsupportedPathsIfNeeded(request, _logger);

        // Phase 2: multi-path → multiple routes sharing the same cluster
        var routeRequests = GrpcGatewayRegistryMapper.ToRegisterRouteRequests(request);
        var clusterName = GrpcGatewayRegistryMapper.BuildClusterName(request);
        var destinations = GrpcGatewayRegistryMapper.BuildDestinations(request);
        var loadBalancingPolicy = GrpcGatewayRegistryMapper.MapLoadBalancingPolicy(request.LoadBalancing);

        var cluster = new Yarp.ReverseProxy.Configuration.ClusterConfig
        {
            ClusterId = clusterName,
            LoadBalancingPolicy = loadBalancingPolicy,
            Destinations = destinations.ToDictionary(d => d.Key,
                d => new Yarp.ReverseProxy.Configuration.DestinationConfig { Address = d.Value }),
            Metadata = request.Metadata.ToDictionary(p => p.Key, p => p.Value)
        };
        var routes = routeRequests.Select(r => new Yarp.ReverseProxy.Configuration.RouteConfig
        {
            RouteId = r.RouteName,
            ClusterId = clusterName,
            Order = r.Order,
            Match = new() { Path = r.MatchPath }
        }).ToList();
        RegistrationLeaseResult? leased = null;
        var serviceIdentity = GrpcGatewayRegistryMapper.BuildRouteName(request);
        if (string.IsNullOrWhiteSpace(request.InstanceId) && (_dynamicConfigService.HasLeasedService(serviceIdentity) || request.LeaseDurationSeconds != 0))
        {
            return new() { Success = false, Status = "ValidationRejected", Message = "InstanceId and lease ownership are required for leased services." };
        }

        if (request.LeaseDurationSeconds != 0)
        {
            leased = await _dynamicConfigService.RegisterLeasedInstanceAsync(serviceIdentity, request.InstanceId, cluster, routes,
                request.LeaseToken, request.LeaseDurationSeconds, context.CancellationToken);
        }

        var result = leased is not null ? leased.Outcome : string.IsNullOrWhiteSpace(request.InstanceId)
            ? await _dynamicConfigService.ImportBatchAsync([cluster], routes, "grpc", "grpc-client", null, context.CancellationToken)
            : await _dynamicConfigService.RegisterInstanceAsync(GrpcGatewayRegistryMapper.BuildRouteName(request), request.InstanceId, cluster, routes, context.CancellationToken);
        var response = new RegisterServiceResponse
        {
            Success = result.Success,
            Message = result.Message,
            Status = result.Status.ToString(),
            Lease = MapLease(leased?.Lease),
            ClusterId = clusterName,
            RegisteredAt = result.Success ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 0
        };
        if (result.PersistedVersion is { } stored)
        {
            response.PersistedVersion = stored;
        }

        if (result.ActiveVersion is { } active)
        {
            response.ActiveVersion = active;
        }

        if (result.Success)
        {
            response.RouteIds.AddRange(routes.Select(r => r.RouteId));
        }

        return response;
    }

    /// <summary>
    /// Removes the registration for service.
    /// </summary>
    /// <param name="request">The request used for gateway registry gRPC.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    public override async Task<UnregisterServiceResponse> UnregisterService(UnregisterServiceRequest request, ServerCallContext context)
    {
        try
        {
            var serviceId = string.IsNullOrWhiteSpace(request.ServiceId) ? "grpc-service" : request.ServiceId;

            if (!string.IsNullOrWhiteSpace(request.InstanceId))
            {
                var removal = await _dynamicConfigService.UnregisterLeasedInstanceAsync(serviceId, request.InstanceId, request.LeaseToken, context.CancellationToken);
                var instanceResponse = new UnregisterServiceResponse
                { Success = removal.Success, Message = removal.Message, Status = removal.Status.ToString() };
                if (removal.PersistedVersion is { } instanceStored)
                {
                    instanceResponse.PersistedVersion = instanceStored;
                }

                if (removal.ActiveVersion is { } instanceActive)
                {
                    instanceResponse.ActiveVersion = instanceActive;
                }

                return instanceResponse;
            }

            if (_dynamicConfigService.HasLeasedService(serviceId))
            {
                return new() { Success = false, Status = "ValidationRejected", Message = "Leased services require an instance and its lease credential." };
            }

            // Multi-path registration creates routes named "{serviceId}" (single path)
            // or "{serviceId}-path{N}" (one per path). Remove them all; TryRemoveRoute
            // already cleans up the cluster when the last referencing route is removed.
            var routeNames = FindServiceRouteNames(serviceId);
            if (routeNames.Count == 0)
            {
                return new UnregisterServiceResponse
                {
                    Success = false,
                    Status = "NotFound",
                    Message = $"Route '{serviceId}' not found"
                };
            }

            var result = await _dynamicConfigService.BatchDeleteRoutesAsync(routeNames, removeOrphanedClusters: true, "grpc-client", context.CancellationToken);
            var response = new UnregisterServiceResponse
            { Success = result.Success, Message = result.Message, Status = result.Status.ToString() };
            if (result.PersistedVersion is { } stored)
            {
                response.PersistedVersion = stored;
            }

            if (result.ActiveVersion is { } active)
            {
                response.ActiveVersion = active;
            }

            return response;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "gRPC UnregisterService exception for ServiceId={ServiceId}", request?.ServiceId);
            throw new RpcException(new Status(StatusCode.Internal, "Unregistration failed. Inspect the gateway before retrying."));
        }
    }

    /// <summary>
    /// Handles heartbeat gateway registry gRPC.
    /// </summary>
    /// <param name="request">The request used for gateway registry gRPC.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    public override async Task<HeartbeatResponse> Heartbeat(HeartbeatRequest request, ServerCallContext context)
    {
        try
        {
            var serviceId = string.IsNullOrWhiteSpace(request.ServiceId) ? "grpc-service" : request.ServiceId;

            if (!string.IsNullOrEmpty(request.LeaseToken) || _dynamicConfigService.IsLeasedInstance(serviceId, request.InstanceId))
            {
                var result = await _dynamicConfigService.RenewInstanceLeaseAsync(serviceId, request.InstanceId, request.LeaseToken, request.Drain, context.CancellationToken);
                var response = new HeartbeatResponse
                {
                    Success = result.Outcome.Success,
                    Message = result.Outcome.Message,
                    Lease = MapLease(result.Lease),
                    NextHeartbeat = DateTimeOffset.UtcNow.AddSeconds(result.Lease?.RenewalSeconds ?? 30).ToUnixTimeSeconds()
                };
                if (result.Outcome.ActiveVersion is { } active)
                {
                    response.ActiveVersion = active;
                }

                if (result.Outcome.PersistedVersion is { } stored)
                {
                    response.PersistedVersion = stored;
                }

                return response;
            }
            if (request.Drain || string.IsNullOrWhiteSpace(request.InstanceId) && _dynamicConfigService.HasLeasedService(serviceId))
            {
                return new() { Success = false, Message = "A leased instance is required." };
            }

            // Resolve the route name: "{serviceId}" when present, otherwise any
            // "{serviceId}-path{N}" route created by multi-path registration.
            var routeName = ResolveHeartbeatRouteName(serviceId);
            var updated = routeName != null && (string.IsNullOrWhiteSpace(request.InstanceId) ||
                _dynamicConfigService.IsInstanceRegistered(serviceId, request.InstanceId)) && _dynamicConfigService.UpdateHeartbeat(routeName);

            return new HeartbeatResponse
            {
                Success = updated,
                Message = updated ? "heartbeat" : $"Route '{serviceId}' not found",
                NextHeartbeat = DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeSeconds()
            };
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "gRPC Heartbeat exception for ServiceId={ServiceId}", request?.ServiceId);
            throw new RpcException(new Status(StatusCode.Internal, "Heartbeat failed."));
        }
    }

    /// <summary>
    /// Find all route names belonging to a service: the exact "{serviceId}" route and any
    /// "{serviceId}-path{N}" routes created by multi-path registration.
    /// </summary>
    /// <param name="serviceId">The service ID used to find a matching value.</param>
    private List<string> FindServiceRouteNames(string serviceId)
    {
        var names = new List<string>();
        var config = _dynamicConfigService.GetDynamicConfig();
        if (config == null)
        {
            return names;
        }

        foreach (var route in config.Routes)
        {
            var routeId = route.Config.RouteId;
            if (string.IsNullOrWhiteSpace(routeId))
            {
                continue;
            }

            if (routeId.Equals(serviceId, StringComparison.OrdinalIgnoreCase) ||
                IsMultiPathRouteName(routeId, serviceId))
            {
                names.Add(routeId);
            }
        }

        return names;
    }

    /// <summary>
    /// Resolve a route name usable for heartbeat: the exact "{serviceId}" route, or the first
    /// "{serviceId}-path{N}" route when multi-path registration was used. Returns null when none exist.
    /// </summary>
    /// <param name="serviceId">The service ID used for gateway registry gRPC.</param>
    private string? ResolveHeartbeatRouteName(string serviceId)
    {
        var config = _dynamicConfigService.GetDynamicConfig();
        if (config == null)
        {
            return null;
        }

        foreach (var route in config.Routes)
        {
            var routeId = route.Config.RouteId;
            if (string.IsNullOrWhiteSpace(routeId))
            {
                continue;
            }

            if (routeId.Equals(serviceId, StringComparison.OrdinalIgnoreCase))
            {
                return routeId;
            }
        }

        foreach (var route in config.Routes)
        {
            var routeId = route.Config.RouteId;
            if (string.IsNullOrWhiteSpace(routeId))
            {
                continue;
            }

            if (IsMultiPathRouteName(routeId, serviceId))
            {
                return routeId;
            }
        }

        return null;
    }

    /// <summary>
    /// Checks whether "{routeId}" is a multi-path child route of "{serviceId}" (i.e. "{serviceId}-path{N}").
    /// </summary>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="serviceId">The service ID used for gateway registry gRPC.</param>
    private static bool IsMultiPathRouteName(string routeId, string serviceId)
    {
        return routeId.Length > serviceId.Length + 5 &&
            routeId.StartsWith(serviceId + "-path", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(routeId[(serviceId.Length + 5)..], out _);
    }

    /// <summary>
    /// Returns services for the current operation.
    /// </summary>
    /// <param name="request">The request used for gateway registry gRPC.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    public override Task<GetServicesResponse> GetServices(GetServicesRequest request, ServerCallContext context)
    {
        try
        {
            var dynamicConfig = _dynamicConfigService.GetDynamicConfig();
            var services = new List<ServiceInfo>();

            if (dynamicConfig != null)
            {
                foreach (var route in dynamicConfig.Routes.Where(r => string.Equals(r.Source, "grpc", StringComparison.OrdinalIgnoreCase)))
                {
                    var cluster = dynamicConfig.Clusters.FirstOrDefault(c => string.Equals(c.Config.ClusterId, route.Config.ClusterId, StringComparison.OrdinalIgnoreCase));
                    if (request.ActiveOnly && cluster == null)
                    {
                        continue;
                    }

                    var serviceInfo = new ServiceInfo
                    {
                        ServiceId = route.Config.RouteId,
                        ServiceName = route.Config.ClusterId,
                        ClusterId = route.Config.ClusterId,
                        IsHealthy = true,
                        RegisteredAt = new DateTimeOffset(route.CreatedAt).ToUnixTimeSeconds(),
                        LastHeartbeat = cluster?.LastHeartbeat != null
                            ? new DateTimeOffset(cluster.LastHeartbeat.Value).ToUnixTimeSeconds()
                            : 0
                    };

                    var matchPath = route.Config.Match?.Path;
                    if (!string.IsNullOrWhiteSpace(matchPath))
                    {
                        serviceInfo.Paths.Add(matchPath);
                    }

                    if (cluster?.Config.Destinations != null)
                    {
                        foreach (var destination in cluster.Config.Destinations)
                        {
                            serviceInfo.Destinations.Add(new DestinationInfo
                            {
                                DestinationId = destination.Key,
                                Address = destination.Value.Address ?? string.Empty,
                                IsHealthy = true,
                                IsEnabled = true,
                                HealthRatio = 1
                            });
                        }
                    }

                    if (cluster?.Config.Metadata != null)
                    {
                        foreach (var kv in cluster.Config.Metadata)
                        {
                            serviceInfo.Metadata[kv.Key] = kv.Value;
                        }
                    }

                    services.Add(serviceInfo);
                }
            }

            var response = new GetServicesResponse();
            response.Services.AddRange(services);
            return Task.FromResult(response);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "gRPC GetServices exception");
            throw new RpcException(new Status(StatusCode.Internal, "Service lookup failed."));
        }
    }

    /// <summary>
    /// Updates destinations with the supplied values.
    /// </summary>
    /// <param name="request">The request used for gateway registry gRPC.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    public override async Task<UpdateDestinationsResponse> UpdateDestinations(UpdateDestinationsRequest request, ServerCallContext context)
    {
        try
        {
            if (request.Destinations.Count == 0)
            {
                return new UpdateDestinationsResponse
                {
                    Success = false,
                    Status = "ValidationRejected",
                    Message = "At least one destination is required"
                };
            }

            if (string.IsNullOrWhiteSpace(request.InstanceId) || !request.HasExpectedVersion)
            {
                return new UpdateDestinationsResponse
                {
                    Success = false,
                    Status = "ValidationRejected",
                    Message = "InstanceId and ExpectedVersion are required. Use administration for full-cluster replacement."
                };
            }

            if (request.Destinations.Any(d => string.IsNullOrWhiteSpace(d.DestinationId) || string.IsNullOrWhiteSpace(d.Address)) ||
                request.Destinations.Select(d => d.DestinationId).Distinct(StringComparer.Ordinal).Count() != request.Destinations.Count)
            {
                return new UpdateDestinationsResponse { Success = false, Status = "ValidationRejected", Message = "Destination IDs must be unique and addresses must be present." };
            }

            var destinations = request.Destinations.ToDictionary(d => d.DestinationId, d => d.Address);
            var result = await _dynamicConfigService.UpdateLeasedInstanceDestinationsAsync(
                request.ServiceId, request.InstanceId, destinations, request.ExpectedVersion, request.LeaseToken, context.CancellationToken);

            var response = new UpdateDestinationsResponse
            { Success = result.Success, Message = result.Message, Status = result.Status.ToString() };
            if (result.PersistedVersion is { } stored)
            {
                response.PersistedVersion = stored;
            }

            if (result.ActiveVersion is { } active)
            {
                response.ActiveVersion = active;
            }

            return response;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "gRPC UpdateDestinations exception for ServiceId={ServiceId}", request?.ServiceId);
            throw new RpcException(new Status(StatusCode.Internal, "Destination update failed. Inspect the gateway before retrying."));
        }
    }
}

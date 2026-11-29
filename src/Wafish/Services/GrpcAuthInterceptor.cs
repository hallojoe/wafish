using System.Text;
using Wafish.Models;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Wafish.Services;

/// <summary>
/// gRPC server-side auth interceptor. Validates credentials against <see cref="GatewayApiAuthOptions"/>.
/// Enforces the configured ApiKey or BasicAuth mode.
/// Skips validation when auth is not configured (mode=None).
/// </summary>
internal class GrpcAuthInterceptor : Interceptor
{
    private readonly GatewayApiAuthOptions _options;
    private readonly ILogger<GrpcAuthInterceptor> _logger;
    private readonly ControlPlaneAccessPolicy _policy;

    /// <summary>
    /// Creates an instance of <see cref="GrpcAuthInterceptor"/> with the supplied inputs.
    /// </summary>
    /// <param name="options">The options that supply settings for gRPC auth interceptor.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="policy">The policy used for gRPC auth interceptor.</param>
    public GrpcAuthInterceptor(
        IOptions<GatewayApiAuthOptions> options,
        ILogger<GrpcAuthInterceptor> logger,
        ControlPlaneAccessPolicy policy)
    {
        _options = options.Value;
        _logger = logger;
        _policy = policy;
    }

    /// <summary>
    /// Handles unary server handler.
    /// </summary>
    /// <param name="request">The request used for gRPC auth interceptor.</param>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    /// <param name="continuation">The continuation used for gRPC auth interceptor.</param>
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        if (!_policy.IsAllowed(context.GetHttpContext(), _options.Mode == GatewayApiAuthMode.None))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Administration requires HTTPS or an allowed direct loopback connection."));
        }

        if (_options.Mode == GatewayApiAuthMode.None)
        {
            return await continuation(request, context);
        }

        if (!ValidateAuth(context))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid or missing credentials"));
        }

        return await continuation(request, context);
    }

    /// <summary>
    /// Validates auth before it is used.
    /// </summary>
    /// <param name="context">The gRPC call context that provides metadata and cancellation.</param>
    private bool ValidateAuth(ServerCallContext context)
    {
        var headers = new Microsoft.AspNetCore.Http.HeaderDictionary();

        foreach (var entry in context.RequestHeaders.Where(e => !e.IsBinary))
        {
            headers.TryGetValue(entry.Key, out var values);
            headers[entry.Key] = Microsoft.Extensions.Primitives.StringValues.Concat(values, entry.Value);
        }

        return ControlPlaneCredentials.Validate(headers, _options);
    }
}

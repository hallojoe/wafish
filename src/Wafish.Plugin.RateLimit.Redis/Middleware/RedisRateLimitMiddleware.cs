using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wafish.Infrastructure;
using Wafish.Infrastructure.Middleware;
using Wafish.Infrastructure.State;
using Wafish.Models;
using Wafish.Services;
using Wafish.Storage;
using Wafish.Plugins;
using Yarp.ReverseProxy.Model;

namespace Wafish.Plugin.RateLimit.Redis;

/// <summary>
/// Route-level distributed rate limiting middleware. Reads the enabled rate-limit-redis binding
/// from the current gateway snapshot, consults the shared <see cref="IDistributedRateLimitStore"/>
/// and rejects overflowing requests with 429 + Retry-After. Standard rate-limit response headers
/// (X-RateLimit-Limit / X-RateLimit-Remaining) are always attached. When Redis is unreachable the
/// route selects FailClosed (default) or FailOpen.
/// </summary>
public sealed class RedisRateLimitMiddleware : GatewayMiddlewareBase
{
    private readonly ILogger<RedisRateLimitMiddleware> _logger;
    private readonly GatewayPluginExecutionPlanProvider _executionPlans;
    private readonly IDistributedRateLimitStore _store;

    /// <summary>
    /// Creates an instance of <see cref="RedisRateLimitMiddleware"/> with the supplied inputs.
    /// </summary>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="dashOptions">The options that supply settings for Redis rate limit.</param>
    /// <param name="pluginManager">The plugin manager used for Redis rate limit.</param>
    /// <param name="store">The store used for Redis rate limit.</param>
    /// <param name="executionPlans">The provider of the policy plan pinned to the current request.</param>
    /// <param name="yarpConfig">The optional YARP config for this operation.</param>
    public RedisRateLimitMiddleware(
        RequestDelegate next,
        ILogger<RedisRateLimitMiddleware> logger,
        IOptions<GatewayMiddlewareOptions> dashOptions,
        IGatewayPluginManager pluginManager,
        IDistributedRateLimitStore store,
        GatewayPluginExecutionPlanProvider executionPlans,
        IDynamicYarpConfigService? yarpConfig = null)
        : base(next, dashOptions, pluginManager, yarpConfig)
    {
        _logger = logger;
        _store = store;
        _executionPlans = executionPlans;
    }

    /// <summary>
    /// Applies Redis rate limit rules to the current request and continues the pipeline when allowed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        var routeId = context.Features.Get<IReverseProxyFeature>()?.Route?.Config?.RouteId
            ?? context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config.RouteId;
        if (string.IsNullOrWhiteSpace(routeId) ||
            !_executionPlans.Current.RedisRateLimitByRoute.TryGetValue(routeId, out var config) ||
            !config.Enabled)
        {
            await Next(context);
            return;
        }

        context.RequestAborted.ThrowIfCancellationRequested();
        var prefix = string.IsNullOrWhiteSpace(config.KeyPrefix) ? "wafish:rl" : config.KeyPrefix;
        string key;
        if (config.CompiledTenantPartition is { } tenantPolicy)
        {
            var status = RedisTenantIdentity.Resolve(context.User, tenantPolicy, out var tenantKey);
            if (status != 0)
            {
                context.Response.StatusCode = status;
                context.Response.Headers.CacheControl = "no-store";
                await context.Response.WriteAsJsonAsync(new { error = "Tenant quota identity required" }, context.RequestAborted);
                return;
            }
            key = $"{prefix}:tenant:v1:{tenantKey}";
        }
        else
        {
            var clientIp = ClientIpResolver.GetClientIp(context) ?? "unknown";
            key = $"{prefix}:{routeId}:{clientIp}";
        }

        DistributedRateLimitResult result;

        try
        {
            if (string.Equals(config.Algorithm, "DualWindow", StringComparison.OrdinalIgnoreCase))
            {
                result = _store is IDualWindowRateLimitStore dual
                    ? await dual.TryAcquireDualWindowAsync(key, config.Limit, config.WindowSeconds,
                        config.BurstLimit!.Value, config.BurstWindowSeconds!.Value, config.RedisConnectionString, context.RequestAborted)
                    : DistributedRateLimitResult.Unavailable(config.Limit);
            }
            else
            {
                result = await _store.TryAcquireAsync(config.Algorithm, key, config.Limit, config.WindowSeconds,
                    config.BurstBalance, config.RedisConnectionString, context.RequestAborted);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Rate-limit store failed ({FailureType})", ex.GetType().Name);
            result = DistributedRateLimitResult.Unavailable(config.Limit);
        }

        if (!result.Available)
        {
            context.Response.Headers["X-RateLimit-Status"] = "unavailable";
            if (string.Equals(config.FailureMode, "FailOpen", StringComparison.OrdinalIgnoreCase))
            {
                await Next(context);
                return;
            }
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "1";
            await context.Response.WriteAsJsonAsync(new { error = "Rate limit unavailable", message = "The shared rate-limit store is unavailable. Retry later." }, context.RequestAborted);
            return;
        }

        context.Response.Headers["X-RateLimit-Limit"] = result.Limit.ToString();
        context.Response.Headers["X-RateLimit-Remaining"] = result.Remaining.ToString();

        if (!result.Allowed)
        {
            _logger.LogWarning(
                "Distributed rate limit exceeded for {RateLimitKey} (algorithm={Algorithm}, limit={Limit}, window={WindowSeconds}s, retryAfter={RetryAfter}s)",
                key, config.Algorithm, config.Limit, config.WindowSeconds, result.RetryAfterSeconds);

            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.ContentType = "application/json";
            context.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();

            await context.Response.WriteAsJsonAsync(new
            {
                error = "Too Many Requests",
                message = $"Distributed rate limit exceeded. Try again in {result.RetryAfterSeconds}s.",
                retryAfter = result.RetryAfterSeconds
            }, cancellationToken: context.RequestAborted);
            return;
        }

        await Next(context);
    }
}

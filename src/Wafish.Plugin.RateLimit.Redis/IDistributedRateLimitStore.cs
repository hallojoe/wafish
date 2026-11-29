namespace Wafish.Plugin.RateLimit.Redis;

/// <summary>
/// Optional atomic admission against two fixed windows. Rejection consumes neither allowance.
/// </summary>
public interface IDualWindowRateLimitStore
{
    /// <summary>
    /// Attempts to acquire dual window and reports whether it succeeds.
    /// </summary>
    /// <param name="key">The key used for dual window rate limit store.</param>
    /// <param name="limit">The maximum value the operation allows.</param>
    /// <param name="windowSeconds">The window in seconds.</param>
    /// <param name="burstLimit">The burst limit used for dual window rate limit store.</param>
    /// <param name="burstWindowSeconds">The burst window in seconds.</param>
    /// <param name="redisConnectionString">The Redis connection string used for dual window rate limit store.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    ValueTask<DistributedRateLimitResult> TryAcquireDualWindowAsync(string key, long limit, int windowSeconds,
        long burstLimit, int burstWindowSeconds, string? redisConnectionString, CancellationToken cancellationToken = default);
}

/// <summary>
/// Outcome of a single distributed rate-limit acquisition attempt.
/// </summary>
/// <param name="Allowed">Whether the request is within the configured budget.</param>
/// <param name="Limit">The configured capacity (for response headers).</param>
/// <param name="Remaining">Remaining units after this attempt.</param>
/// <param name="RetryAfterSeconds">Seconds until the caller may retry (0 when allowed).</param>
public readonly record struct DistributedRateLimitResult(bool Allowed, long Limit, long Remaining, long RetryAfterSeconds)
{
    public bool Available { get; init; } = true;

    /// <summary>
    /// Handles unavailable distributed rate limit result.
    /// </summary>
    /// <param name="limit">The maximum value the operation allows.</param>
    public static DistributedRateLimitResult Unavailable(long limit)
        => new(false, limit, 0, 1) { Available = false };
}

/// <summary>
/// Abstraction over a distributed counter store used by the Redis rate-limit plugin.
/// Implementations must be thread-safe and report store unavailability.
/// The middleware applies each route failure policy.
/// </summary>
public interface IDistributedRateLimitStore
{
    /// <summary>
    /// Attempts to consume one unit of capacity for <paramref name="key"/> using the
    /// requested algorithm (FixedWindow | SlidingWindow | TokenBucket).
    /// </summary>
    /// <param name="algorithm">Algorithm selector: FixedWindow, SlidingWindow or TokenBucket.</param>
    /// <param name="key">Fully-qualified counter key, e.g. "wafish:rl:{route}:{client}".</param>
    /// <param name="limit">Requests allowed per window (bucket capacity before burst).</param>
    /// <param name="windowSeconds">Window length in seconds.</param>
    /// <param name="burstBalance">Extra burst capacity on top of <paramref name="limit"/> (TokenBucket only).</param>
    /// <param name="redisConnectionString">
    /// Optional per-route Redis connection string. Implementations may fall back to a
    /// process-wide default when null or empty.
    /// </param>
    /// <param name="cancellationToken">Cooperative cancellation token.</param>
    ValueTask<DistributedRateLimitResult> TryAcquireAsync(
        string algorithm,
        string key,
        long limit,
        int windowSeconds,
        int burstBalance,
        string? redisConnectionString,
        CancellationToken cancellationToken = default);
}

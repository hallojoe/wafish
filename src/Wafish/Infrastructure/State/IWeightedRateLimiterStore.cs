using System.Threading.RateLimiting;

namespace Wafish.Infrastructure.State;

/// <summary>
/// Optional atomic acquisition of multiple permits. Existing store implementations remain supported for unit costs.
/// </summary>
public interface IWeightedRateLimiterStore
{
    /// <summary>
    /// Acquire all permits or none. Dispose the returned lease to release partition ownership.
    /// </summary>
    /// <param name="key">The key used for weighted rate limiter store.</param>
    /// <param name="permitCount">The permit count used for weighted rate limiter store.</param>
    /// <param name="factory">The factory used for weighted rate limiter store.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    ValueTask<RateLimitLease?> AcquireWeightedAsync(string key, int permitCount, Func<RateLimiter> factory,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional weighted acquisition from a retained named quota policy.
/// </summary>
public interface IWeightedGroupedRateLimiterStore
{
    /// <summary>
    /// Acquire all permits or none under the retained group policy. The caller must dispose the lease.
    /// </summary>
    /// <param name="group">The group used for weighted grouped rate limiter store.</param>
    /// <param name="policy">The policy used for weighted grouped rate limiter store.</param>
    /// <param name="partition">The partition used for weighted grouped rate limiter store.</param>
    /// <param name="permitCount">The permit count used for weighted grouped rate limiter store.</param>
    /// <param name="factory">The factory used for weighted grouped rate limiter store.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    ValueTask<RateLimitLease?> AcquireWeightedGroupedAsync(string group, string policy, string partition, int permitCount,
        Func<RateLimiter> factory, CancellationToken cancellationToken = default);
}

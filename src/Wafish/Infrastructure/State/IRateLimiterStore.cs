using System.Threading.RateLimiting;

namespace Wafish.Infrastructure.State;

/// <summary>
/// Manages in-memory rate limiter instances. Registered as a Singleton so that
/// rate limiter lifecycle (creation, cleanup, disposal) is controlled by DI.
/// </summary>
public interface IRateLimiterStore
{
    /// <summary>
    /// Reserve a partition until the returned lease is disposed. Null means partition capacity is exhausted.
    /// </summary>
    /// <param name="key">The key used for rate limiter store.</param>
    /// <param name="factory">The factory used for rate limiter store.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    ValueTask<RateLimitLease?> AcquireAsync(string key, Func<RateLimiter> factory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Current number of limiters.
    /// </summary>
    int Count { get; }

    /// <summary>
    /// Evict stale, fully idle entries only. Active and queued leases retain their partitions.
    /// The maxCount argument remains for compatibility; admission enforces the store capacity.
    /// </summary>
    /// <param name="staleThreshold">The stale threshold used for rate limiter store.</param>
    /// <param name="maxCount">The max count used for rate limiter store.</param>
    void Cleanup(TimeSpan staleThreshold, int maxCount);
}

/// <summary>
/// Wrapper tracking last access time for stale-eviction cleanup strategy.
/// </summary>
public sealed class RateLimiterEntry
{
    public RateLimiter Limiter { get; }
    public DateTime LastAccessedAt { get; set; }

    /// <summary>
    /// Creates an instance of <see cref="RateLimiterEntry"/> with the supplied inputs.
    /// </summary>
    /// <param name="limiter">The limiter used for rate limiter entry.</param>
    public RateLimiterEntry(RateLimiter limiter)
    {
        Limiter = limiter;
        LastAccessedAt = DateTime.Now;
    }
}

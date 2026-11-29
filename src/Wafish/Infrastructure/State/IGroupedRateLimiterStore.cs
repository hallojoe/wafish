using System.Threading.RateLimiting;

namespace Wafish.Infrastructure.State;

/// <summary>
/// Optional support for shared group policies. Existing custom stores remain source-compatible.
/// </summary>
public interface IGroupedRateLimiterStore
{
    /// <summary>
    /// Read-only compatibility check. Must not create or remove counters.
    /// </summary>
    /// <param name="group">The group used for grouped rate limiter store.</param>
    /// <param name="policy">The policy used for grouped rate limiter store.</param>
    bool IsGroupPolicyCompatible(string group, string policy);
    /// <summary>
    /// Atomically acquire a partition under the retained group policy.
    /// </summary>
    /// <param name="group">The group used for grouped rate limiter store.</param>
    /// <param name="policy">The policy used for grouped rate limiter store.</param>
    /// <param name="partition">The partition used for grouped rate limiter store.</param>
    /// <param name="factory">The factory used for grouped rate limiter store.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    ValueTask<RateLimitLease?> AcquireGroupedAsync(string group, string policy, string partition,
        Func<RateLimiter> factory, CancellationToken cancellationToken = default);
}

/// <summary>
/// An older request or retained counter owns a different policy for this group.
/// </summary>
/// <param name="group">The group included in this rate limit group policy conflict exception.</param>
public sealed class RateLimitGroupPolicyConflictException(string group)
    : InvalidOperationException($"Quota group '{group}' still owns another policy.");

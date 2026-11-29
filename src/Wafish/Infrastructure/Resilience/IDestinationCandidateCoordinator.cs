using Microsoft.AspNetCore.Http;
using Yarp.ReverseProxy.Model;

namespace Wafish.Infrastructure.Resilience;

/// <summary>
/// Defines the operations that callers use for destination candidate coordinator.
/// </summary>
public interface IDestinationCandidateCoordinator
{
    /// <summary>
    /// Applies destination candidate coordinator to the current operation.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="excludeAttempted">The exclude attempted used for destination candidate coordinator.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    ValueTask<IReadOnlyList<DestinationState>> ApplyAsync(HttpContext context, bool excludeAttempted, CancellationToken cancellationToken = default);

    /// <summary>
    /// Handles mark attempted.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="destination">The destination used for destination candidate coordinator.</param>
    void MarkAttempted(HttpContext context, DestinationState? destination);
}

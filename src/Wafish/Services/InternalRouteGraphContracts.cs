using Microsoft.AspNetCore.Http;

namespace Wafish.Services;

/// <summary>
/// A bounded request resolved from an aggregate dependency graph.
/// </summary>
/// <param name="Call">The call included in this internal route request.</param>
public sealed record InternalRouteRequest(InternalRouteCall Call)
{
    public string Method { get; init; } = "GET";
    public ReadOnlyMemory<byte> Body { get; init; }
    public string? ContentType { get; init; }
}

/// <summary>
/// Owns one immutable routing generation for all resolved children.
/// </summary>
public interface IInternalRouteGraph : IAsyncDisposable
{
    long SnapshotVersion { get; }

    /// <summary>
    /// Prepares child for the next stage.
    /// </summary>
    /// <param name="index">The index used for internal route graph.</param>
    /// <param name="request">The request used for internal route graph.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task PrepareChildAsync(int index, InternalRouteRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Runs the pending internal route graph work and reports the result.
    /// </summary>
    /// <param name="index">The index used for internal route graph.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken cancellationToken);
}

/// <summary>
/// Optional capability for dependent calls. Existing batch executors remain compatible.
/// </summary>
public interface IInternalRouteGraphExecutor
{
    /// <summary>
    /// Prepares graph for the next stage.
    /// </summary>
    /// <param name="parent">The HTTP context that carries the request and response.</param>
    /// <param name="routeUids">The route UIDs used for internal route graph executor.</param>
    /// <param name="maxResponseBytes">The max response bytes used for internal route graph executor.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<IInternalRouteGraph> PrepareGraphAsync(HttpContext parent, IReadOnlyList<string> routeUids,
        int maxResponseBytes, CancellationToken cancellationToken);
}

/// <summary>
/// Optional replay through current request policies, substituting a saved response at the forwarding boundary.
/// </summary>
public interface IInternalRouteCacheReplay
{
    /// <summary>
    /// Reuses the recorded result for internal route cache replay.
    /// </summary>
    /// <param name="index">The index used for internal route cache replay.</param>
    /// <param name="response">The response used for internal route cache replay.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<InternalRouteResponse> ReplayAsync(int index, InternalRouteResponse response, CancellationToken cancellationToken);
}

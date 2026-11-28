using Microsoft.AspNetCore.Http;

namespace Wafish.Services;

/// <summary>A bounded request resolved from an aggregate dependency graph.</summary>
public sealed record InternalRouteRequest(InternalRouteCall Call)
{
    public string Method { get; init; } = "GET";
    public ReadOnlyMemory<byte> Body { get; init; }
    public string? ContentType { get; init; }
}

/// <summary>Owns one immutable routing generation for all resolved children.</summary>
public interface IInternalRouteGraph : IAsyncDisposable
{
    long SnapshotVersion { get; }
    Task PrepareChildAsync(int index, InternalRouteRequest request, CancellationToken cancellationToken);
    Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken cancellationToken);
}

/// <summary>Optional capability for dependent calls. Existing batch executors remain compatible.</summary>
public interface IInternalRouteGraphExecutor
{
    Task<IInternalRouteGraph> PrepareGraphAsync(HttpContext parent, IReadOnlyList<string> routeUids,
        int maxResponseBytes, CancellationToken cancellationToken);
}

/// <summary>Optional replay through current request policies, substituting a saved response at the forwarding boundary.</summary>
public interface IInternalRouteCacheReplay
{
    Task<InternalRouteResponse> ReplayAsync(int index, InternalRouteResponse response, CancellationToken cancellationToken);
}

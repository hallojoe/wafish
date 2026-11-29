using Microsoft.AspNetCore.Http;
using System.Text.Json.Serialization;

namespace Wafish.Services;

/// <summary>
/// Describes a gateway route call made from inside the request pipeline.
/// </summary>
/// <param name="RouteUid">The stable identifier of the route, which persists through renames.</param>
/// <param name="Path">The path included in this internal route call.</param>
/// <param name="QueryString">The query string included in this internal route call.</param>
/// <param name="ForwardHeaders">The optional forward headers for this operation.</param>
public sealed record InternalRouteCall(string RouteUid, string Path, string QueryString = "", IReadOnlyList<string>? ForwardHeaders = null);
/// <summary>
/// Captures status, headers, and body returned from an internal route call.
/// </summary>
/// <param name="StatusCode">The HTTP status code for the response.</param>
/// <param name="ContentType">The content type included in this internal route response.</param>
/// <param name="ContentEncoding">The content encoding included in this internal route response.</param>
/// <param name="RetryAfter">The retry after included in this internal route response.</param>
/// <param name="Body">The body included in this internal route response.</param>
public sealed record InternalRouteResponse(int StatusCode, string? ContentType, string? ContentEncoding, string? RetryAfter, byte[] Body)
{
    /// <summary>
    /// Null means the executor has not established a cache lifetime.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? CacheLifetime { get; init; }
    /// <summary>
    /// Digest of the isolated authenticated principal and prepared request headers. Never log this value.
    /// </summary>
    [JsonIgnore]
    public string? CacheIdentity { get; init; }
}
/// <summary>
/// Carries the response status and error code for a failed internal route call.
/// </summary>
/// <param name="statusCode">The HTTP status code for the response.</param>
/// <param name="code">The code included in this internal route exception.</param>
public sealed class InternalRouteException(int statusCode, string code) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}
/// <summary>
/// A prepared batch owns its contexts and a runtime lease until all child calls finish.
/// </summary>
public interface IInternalRouteBatch : IAsyncDisposable
{
    long SnapshotVersion { get; }

    /// <summary>
    /// Runs the pending internal route batch work and reports the result.
    /// </summary>
    /// <param name="index">The index used for internal route batch.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<InternalRouteResponse> ExecuteAsync(int index, CancellationToken cancellationToken);
}
/// <summary>
/// Defines the operations that callers use for internal route executor.
/// </summary>
public interface IInternalRouteExecutor
{
    /// <summary>
    /// Prepares internal route executor for the next stage.
    /// </summary>
    /// <param name="parent">The HTTP context that carries the request and response.</param>
    /// <param name="calls">The calls used for internal route executor.</param>
    /// <param name="maxResponseBytes">The max response bytes used for internal route executor.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<IInternalRouteBatch> PrepareAsync(HttpContext parent, IReadOnlyList<InternalRouteCall> calls, int maxResponseBytes, CancellationToken cancellationToken);
}
/// <summary>
/// Validates cross-route relationships before a candidate snapshot is persisted or activated.
/// </summary>
public interface IGatewaySnapshotValidator
{
    /// <summary>
    /// Checks the supplied snapshot before it is used by gateway snapshot validator.
    /// </summary>
    /// <param name="snapshot">The compiled routes, clusters, and policies to use for this operation.</param>
    void Validate(GatewaySnapshot snapshot);
}

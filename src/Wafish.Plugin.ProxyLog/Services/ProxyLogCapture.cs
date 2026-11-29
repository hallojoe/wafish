using System.Diagnostics;
using Wafish.Plugin.ProxyLog.Models;
using Microsoft.AspNetCore.Http;
using Yarp.ReverseProxy.Model;

namespace Wafish.Plugin.ProxyLog.Services;

/// <summary>
/// Builds and stores proxy log entries. Extracted from YarpRequestCaptureMiddleware
/// to separate log entry construction from HTTP pipeline orchestration.
/// </summary>
public interface IProxyLogCapture
{
    /// <summary>
    /// Builds and stores both ProxyRequest and ProxyResponse log entries.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="proxyFeature">The proxy feature used for proxy log capture.</param>
    /// <param name="upstreamPath">The upstream path used for proxy log capture.</param>
    /// <param name="routeId">The configured ID of the gateway route.</param>
    /// <param name="clusterId">The configured ID of the destination cluster.</param>
    /// <param name="timestamp">The recorded time for this value.</param>
    /// <param name="elapsed">The elapsed used for proxy log capture.</param>
    /// <param name="requestHeaders">The request headers used for proxy log capture.</param>
    /// <param name="requestBody">The request body used for proxy log capture.</param>
    /// <param name="requestBodyTruncated">The request body truncated used for proxy log capture.</param>
    /// <param name="responseBodyText">The response body text used for proxy log capture.</param>
    /// <param name="responseTruncated">The response truncated used for proxy log capture.</param>
    /// <param name="responseHeaders">The response headers used for proxy log capture.</param>
    /// <param name="downstreamText">The downstream text used for proxy log capture.</param>
    /// <param name="downstreamTruncated">The downstream truncated used for proxy log capture.</param>
    void CaptureLogEntry(
        HttpContext context,
        IReverseProxyFeature? proxyFeature,
        string upstreamPath,
        string? routeId,
        string? clusterId,
        DateTime timestamp,
        TimeSpan elapsed,
        HeaderList? requestHeaders,
        string requestBody,
        bool requestBodyTruncated,
        string? responseBodyText,
        bool responseTruncated,
        HeaderList? responseHeaders,
        string? downstreamText,
        bool downstreamTruncated);
}

/// <summary>
/// Default implementation that creates <see cref="LogEntry"/> records and adds them to <see cref="IProxyLogStore"/>.
/// </summary>
public sealed class ProxyLogCapture : IProxyLogCapture
{
    private readonly IProxyLogStore _store;

    /// <summary>
    /// Creates an instance of <see cref="ProxyLogCapture"/> with the supplied inputs.
    /// </summary>
    /// <param name="store">The store used for proxy log capture.</param>
    public ProxyLogCapture(IProxyLogStore store)
    {
        _store = store;
    }

    /// <inheritdoc/>
    public void CaptureLogEntry(
        HttpContext context,
        IReverseProxyFeature? proxyFeature,
        string upstreamPath,
        string? routeId,
        string? clusterId,
        DateTime timestamp,
        TimeSpan elapsed,
        HeaderList? requestHeaders,
        string requestBody,
        bool requestBodyTruncated,
        string? responseBodyText,
        bool responseTruncated,
        HeaderList? responseHeaders,
        string? downstreamText,
        bool downstreamTruncated)
    {
        var traceId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

        // ProxyRequest entry
        _store.Add(new LogEntry
        {
            Timestamp = timestamp,
            EventType = LogEventType.ProxyRequest,
            Level = "Information",
            Message = null,
            TraceId = traceId,
            Method = context.Request.Method,
            UpstreamPath = upstreamPath,
            RequestHeaders = requestHeaders,
            RequestBody = requestBody,
            RequestBodyTruncated = requestBodyTruncated
        });

        // ProxyResponse entry
        var downstreamUrl = ProxyLogBodyReader.GetDownstreamUrl(context)
            ?? BuildDownstreamUrl(proxyFeature, context.Request);
        var downstreamMethod = ProxyLogBodyReader.GetDownstreamMethod(context);

        _store.Add(new LogEntry
        {
            Timestamp = DateTime.UtcNow,
            EventType = LogEventType.ProxyResponse,
            Level = ProxyLogBodyReader.GetLogLevel(context.Response.StatusCode),
            Message = null,
            TraceId = traceId,
            RouteId = routeId,
            ClusterId = clusterId,
            Method = context.Request.Method,
            UpstreamPath = upstreamPath,
            DownstreamUrl = downstreamUrl,
            DownstreamMethod = downstreamMethod,
            DownstreamBody = downstreamText,
            DownstreamBodyTruncated = downstreamTruncated,
            StatusCode = context.Response.StatusCode,
            ElapsedMs = elapsed.TotalMilliseconds,
            ResponseHeaders = responseHeaders,
            ResponseBody = responseBodyText,
            ResponseBodyTruncated = responseTruncated
        });
    }

    /// <summary>
    /// Builds downstream URL from the supplied inputs.
    /// </summary>
    /// <param name="proxy">The proxy used for proxy log capture.</param>
    /// <param name="request">The incoming HTTP request to inspect.</param>
    private static string? BuildDownstreamUrl(IReverseProxyFeature? proxy, HttpRequest request)
    {
        if (proxy?.ProxiedDestination?.Model?.Config?.Address is not { } baseUrl)
        {
            return null;
        }

        baseUrl = baseUrl.TrimEnd('/');
        var originalPath = request.Path.Value ?? "/";
        var downstreamPath = originalPath;
        var matchPath = proxy.Route?.Config?.Match?.Path;

        var catchAllValue = ExtractCatchAllValue(originalPath, matchPath);

        var transforms = proxy.Route?.Config?.Transforms;
        if (transforms != null)
        {
            foreach (var tf in transforms)
            {
                if (tf.TryGetValue("PathRemovePrefix", out var prefix) && !string.IsNullOrEmpty(prefix))
                {
                    if (downstreamPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        downstreamPath = downstreamPath[prefix.Length..];
                        if (downstreamPath.Length == 0)
                        {
                            downstreamPath = "/";
                        }
                    }
                }
                else if (tf.TryGetValue("PathPrefix", out var pathPrefix) && !string.IsNullOrEmpty(pathPrefix))
                {
                    downstreamPath = pathPrefix + downstreamPath;
                }

                string? pathPattern;
                if (tf.TryGetValue("PathSet", out var set) && !string.IsNullOrEmpty(set))
                {
                    pathPattern = set;
                }
                else if (tf.TryGetValue("PathPattern", out var pp) && !string.IsNullOrEmpty(pp))
                {
                    pathPattern = pp;
                }
                else
                {
                    pathPattern = null;
                }

                if (pathPattern != null)
                {
                    if (catchAllValue != null && pathPattern.Contains("{**catch-all}"))
                    {
                        downstreamPath = pathPattern.Replace("{**catch-all}", catchAllValue);
                    }
                    else
                    {
                        downstreamPath = pathPattern;
                    }
                }
            }
        }

        return baseUrl + downstreamPath + request.QueryString;
    }

    /// <summary>
    /// Extracts catch all value from the supplied data.
    /// </summary>
    /// <param name="requestPath">The request path used for proxy log capture.</param>
    /// <param name="matchPath">The match path used for proxy log capture.</param>
    private static string? ExtractCatchAllValue(string requestPath, string? matchPath)
    {
        if (string.IsNullOrEmpty(matchPath))
        {
            return null;
        }

        var idx = matchPath.IndexOf("{**", StringComparison.Ordinal);
        if (idx < 0)
        {
            return null;
        }

        var prefix = matchPath[..idx];
        if (requestPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return requestPath[prefix.Length..].TrimStart('/');
        }

        return null;
    }
}

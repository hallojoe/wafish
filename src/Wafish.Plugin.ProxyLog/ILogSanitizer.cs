using Wafish.Plugin.ProxyLog.Models;
using Microsoft.AspNetCore.Http;

namespace Wafish.Plugin.ProxyLog;

/// <summary>
/// Sanitizes sensitive information from log entries.
/// Interface defined in the plugin; implementation provided by Dashboard.
/// </summary>
public interface ILogSanitizer
{
    /// <summary>
    /// Handles sanitize headers.
    /// </summary>
    /// <param name="headers">The HTTP headers used for this operation.</param>
    HeaderList? SanitizeHeaders(IHeaderDictionary? headers);

    /// <summary>
    /// Handles sanitize query string.
    /// </summary>
    /// <param name="queryString">The query string used for log sanitizer.</param>
    string? SanitizeQueryString(string? queryString);

    /// <summary>
    /// Handles sanitize JSON body.
    /// </summary>
    /// <param name="body">The body used for log sanitizer.</param>
    string? SanitizeJsonBody(string? body);

    /// <summary>
    /// Handles sanitize body.
    /// </summary>
    /// <param name="body">The body used for log sanitizer.</param>
    /// <param name="contentType">The content type used for log sanitizer.</param>
    string? SanitizeBody(string? body, string? contentType);

    /// <summary>
    /// Limits text to the allowed length.
    /// </summary>
    /// <param name="text">The input text to inspect or convert.</param>
    /// <param name="truncated">Receives the truncated when the operation succeeds.</param>
    string? TruncateText(string? text, out bool truncated);
}

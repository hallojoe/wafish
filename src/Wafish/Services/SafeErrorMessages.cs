using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Wafish.Services;

/// <summary>
/// Builds safe error messages for HTTP responses without leaking secrets in production.
/// </summary>
public static partial class SafeErrorMessages
{
    /// <summary>
    /// Creates safe error messages from the supplied inputs.
    /// </summary>
    /// <param name="httpContext">The HTTP context that carries the request and response.</param>
    /// <param name="operation">The operation used for safe error messages.</param>
    /// <param name="exception">The exception that caused the failure.</param>
    public static string Create(HttpContext httpContext, string operation, Exception exception)
    {
        var env = httpContext.RequestServices.GetService<IHostEnvironment>();
        if (env?.IsDevelopment() == true)
        {
            return $"{operation}: {Redact(exception.Message)}";
        }

        return $"{operation}. TraceId: {httpContext.TraceIdentifier}";
    }

    /// <summary>
    /// Removes sensitive details from safe error messages output.
    /// </summary>
    /// <param name="value">The value used for safe error messages.</param>
    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var text = value;
        text = SecretAssignmentRegex().Replace(text, "$1=***REDACTED***");
        text = ConnectionStringPasswordRegex().Replace(text, "$1=***REDACTED***");
        return text;
    }

    [GeneratedRegex("(?i)(password|pwd|token|secret|api[-_]?key|access[_-]?token|refresh[_-]?token)\\s*=\\s*[^;\\s,}]+")]
    private static partial Regex SecretAssignmentRegex();

    [GeneratedRegex("(?i)(password|pwd)\\s*=\\s*[^;]+")]
    private static partial Regex ConnectionStringPasswordRegex();
}

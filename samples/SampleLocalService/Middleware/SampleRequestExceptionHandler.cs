using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace SampleLocalService.Middleware;

/// <summary>
/// Returns a controlled error response when the sample backend throws an exception.
/// </summary>
/// <param name="logger">The logger used to record events and failures.</param>
internal sealed class SampleRequestExceptionHandler(ILogger<SampleRequestExceptionHandler> logger) : IExceptionHandler
{
    /// <summary>
    /// Attempts to handle and reports whether it succeeds.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="exception">The exception that caused the failure.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge })
        {
            return false;
        }

        logger.LogWarning("Rejected an oversized sample request.");
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status413PayloadTooLarge,
            Title = "The sample request body exceeds its allowed size."
        }, options: (System.Text.Json.JsonSerializerOptions?)null, contentType: "application/problem+json", cancellationToken: cancellationToken);
        return true;
    }
}

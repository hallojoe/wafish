using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace SampleLocalService.Controllers;

/// <summary>
/// Exposes sample backend endpoints that identify the instance serving each request.
/// </summary>
/// <param name="identity">The identity included in this local service.</param>
[ApiController]
[Route("/api/local-service/[action]")]
public class LocalServiceController(SampleInstanceIdentity identity) : ControllerBase
{
    /// <summary>
    /// Streams bounded synthetic records and stops when the client disconnects.
    /// </summary>
    /// <param name="request">The request used for local service.</param>
    /// <param name="logger">The logger used to record events and failures.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    [HttpGet]
    [ProducesResponseType(typeof(SampleStreamResponse), StatusCodes.Status200OK, "application/x-ndjson")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Stream([FromQuery] SampleStreamRequest request,
        [FromServices] ILogger<LocalServiceController> logger, CancellationToken cancellationToken)
    {
        if ((long)(request.Chunks - 1) * request.IntervalMilliseconds > 30000)
        {
            return Problem(statusCode: 400, title: "Scheduled stream duration cannot exceed 30 seconds.");
        }

        Response.ContentType = "application/x-ndjson; charset=utf-8";
        Response.Headers.CacheControl = "no-store, no-transform";
        var written = 0;

        try
        {
            for (var sequence = 1; sequence <= request.Chunks; sequence++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = new SampleStreamResponse(sequence, identity.Value,
                    System.Diagnostics.Activity.Current?.TraceId.ToString(), "Synthetic sample record");
                await JsonSerializer.SerializeAsync(Response.Body, record, StreamJson, cancellationToken);
                await Response.WriteAsync("\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
                written++;
                if (sequence < request.Chunks)
                {
                    await Task.Delay(request.IntervalMilliseconds, cancellationToken);
                }
            }

            return new EmptyResult();
        }
        finally
        {
            logger.LogInformation(new EventId(5201, "SampleStreamEnded"),
                "Sample stream ended after {Chunks} chunks; cancelled: {Cancelled}", written, cancellationToken.IsCancellationRequested);
        }
    }

    private static readonly JsonSerializerOptions StreamJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Handles ping local service.
    /// </summary>
    [HttpGet]
    public IActionResult Ping()
    {
        return Ok(new
        {
            code = 200,
            service = "SampleLocalService",
            instance = identity.Value,
            traceId = System.Diagnostics.Activity.Current?.TraceId.ToString(),
            time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        });
    }

    /// <summary>
    /// Handles echo local service.
    /// </summary>
    /// <param name="message">The diagnostic or user-facing text to report.</param>
    [HttpGet]
    public IActionResult Echo([FromQuery] string? message)
    {
        return Ok(new
        {
            code = 200,
            message = message ?? "hello from local service",
            instance = identity.Value,
            traceId = System.Diagnostics.Activity.Current?.TraceId.ToString()
        });
    }

    /// <summary>
    /// Handles echo post.
    /// </summary>
    /// <param name="body">The body used for local service.</param>
    [HttpPost]
    public IActionResult EchoPost([FromBody] object? body)
    {
        return Ok(new
        {
            code = 200,
            received = body,
            instance = identity.Value,
            traceId = System.Diagnostics.Activity.Current?.TraceId.ToString()
        });
    }
}

/// <summary>
/// Bounds the synthetic stream's record count and delay between records.
/// </summary>
public sealed record SampleStreamRequest
{
    [Range(1, 100)] public int Chunks { get; init; } = 5;
    [Range(0, 1000)] public int IntervalMilliseconds { get; init; } = 250;
}

/// <summary>
/// One newline-delimited synthetic stream record.
/// </summary>
/// <param name="Sequence">The sequence included in this sample stream response.</param>
/// <param name="Instance">The instance included in this sample stream response.</param>
/// <param name="TraceId">The trace ID included in this sample stream response.</param>
/// <param name="Message">The diagnostic or user-facing text to report.</param>
public sealed record SampleStreamResponse(int Sequence, string Instance, string? TraceId, string Message);

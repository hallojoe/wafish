using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Wafish.Plugin.Media;

/// <summary>
/// Serves one authorized media route using the source pinned during activation.
/// </summary>
internal static class MediaDelivery
{
    /// <summary>
    /// Serve a metadata response, a streamed body, or a temporary redirect.
    /// </summary>
    /// <param name="context">The authorized HTTP request.</param>
    /// <param name="route">The compiled media binding.</param>
    /// <param name="catalog">The host source catalog.</param>
    /// <param name="clock">The clock used to bound link expiry.</param>
    public static async Task ServeAsync(HttpContext context, MediaRoute route, MediaCatalog catalog, TimeProvider clock)
    {
        var request = context.Request;
        var response = context.Response;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            response.Headers.Allow = "GET, HEAD";
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }
        var key = request.RouteValues[route.Parameter] as string;
        if (!MediaCatalog.ValidKey(key))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var source = route.Pinned ? route.Source : catalog.FindActive(route.Source.Name);
        if (source == null)
        {
            response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        key = catalog.ObjectKey(source, key!);
        if (!MediaCatalog.ValidKey(key))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var origin = catalog.Origin(source);
        response.Headers.CacheControl = "private, no-store";
        try
        {
            if (route.Redirect)
            {
                var signed = await origin.SignAsync(key, request.Method, clock.GetUtcNow().AddMinutes(5), context.RequestAborted);
                response.Headers.Location = signed.AbsoluteUri;
                response.StatusCode = StatusCodes.Status307TemporaryRedirect;
                return;
            }

            var properties = await origin.DescribeAsync(key, context.RequestAborted);
            var stream = new MediaReadStream(context, origin, key, properties);
            await Results.Stream(stream, properties.ContentType, lastModified: properties.LastModified,
                entityTag: EntityTagHeaderValue.Parse(properties.ETag), enableRangeProcessing: true).ExecuteAsync(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            context.Abort();
        }
        catch (Exception error) when (error is MediaOriginException or IOException or HttpRequestException or OperationCanceledException)
        {
            if (response.HasStarted)
            {
                context.Abort();
                return;
            }
            response.Clear();
            response.Headers.CacheControl = "no-store";
            response.StatusCode = error is MediaOriginException failure ? failure.Status : StatusCodes.Status502BadGateway;
        }
    }
}

/// <summary>
/// Opens only the byte interval selected by ASP.NET Core after evaluating request preconditions.
/// </summary>
internal sealed class MediaReadStream(HttpContext context, IMediaOrigin origin, string key, MediaProperties properties) : Stream
{
    private Stream? _body;
    private long _position;

    /// <inheritdoc/>
    public override bool CanRead => true;
    /// <inheritdoc/>
    public override bool CanSeek => true;
    /// <inheritdoc/>
    public override bool CanWrite => false;
    /// <inheritdoc/>
    public override long Length => properties.Length;
    /// <inheritdoc/>
    public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin basis)
    {
        var position = basis switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(basis))
        };
        if (position < 0 || position > Length || _body != null)
        {
            throw new IOException("Invalid media stream position.");
        }
        return _position = position;
    }

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position == Length || buffer.IsEmpty)
        {
            return 0;
        }
        _body ??= await origin.OpenAsync(key, properties.ETag, _position,
            context.Response.ContentLength ?? Length - _position, cancellationToken);
        var read = await _body.ReadAsync(buffer, cancellationToken);
        _position += read;
        return read;
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _body?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    /// <inheritdoc/>
    public override void Flush() => throw new NotSupportedException();
    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();
}

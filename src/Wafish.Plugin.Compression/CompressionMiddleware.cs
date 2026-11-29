using System.IO.Compression;
using Wafish.Models;
using Wafish.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Yarp.ReverseProxy.Model;

namespace Wafish.Plugin.Compression;

/// <summary>
/// Route-scoped compression with a bounded prefix and immediate streaming after selection.
/// </summary>
/// <param name="next">The next component in the HTTP request pipeline.</param>
/// <param name="plans">The provider of the policy plan pinned to the current request.</param>
public sealed class CompressionMiddleware(RequestDelegate next, GatewayPluginExecutionPlanProvider plans)
{
    private readonly CompressionMetricStore? _metrics;
    private readonly TimeProvider _time = TimeProvider.System;

    /// <summary>
    /// Creates an instance of <see cref="CompressionMiddleware"/> with the supplied inputs.
    /// </summary>
    /// <param name="next">The next component in the HTTP request pipeline.</param>
    /// <param name="plans">The provider of the policy plan pinned to the current request.</param>
    /// <param name="metrics">The optional metrics for this operation.</param>
    /// <param name="timeProvider">The clock used to measure time and schedule delays.</param>
    [ActivatorUtilitiesConstructor]
    public CompressionMiddleware(RequestDelegate next, GatewayPluginExecutionPlanProvider plans,
        CompressionMetricStore? metrics = null, TimeProvider? timeProvider = null) : this(next, plans)
    {
        _metrics = metrics;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Applies compression rules to the current request and continues the pipeline when allowed.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        var routeId = context.Features.Get<IReverseProxyFeature>()?.Route?.Config?.RouteId;
        if (string.IsNullOrWhiteSpace(routeId) || !plans.Current.CompressionByRoute.TryGetValue(routeId, out var config) || !config.Enabled)
        {
            await next(context);
            return;
        }
        AppendVary(context.Response.Headers);
        context.Response.OnStarting(() =>
{
    AppendVary(context.Response.Headers);
    return Task.CompletedTask;
});
        var encoding = SelectEncoding(context.Request.Headers.AcceptEncoding.ToArray(), config.AllowedEncodings);
        if (HttpMethods.IsHead(context.Request.Method) || context.Request.Headers.ContainsKey("Range") || HasNoTransform(context.Request.Headers))
        {
            encoding = null;
        }

        if (encoding == null && _metrics == null)
        {
            await next(context);
            return;
        }

        var original = context.Response.Body;
        var stream = new CompressionWriteStream(context, original, config, encoding, _time);
        var outcome = CompressionMetricOutcome.Completed;
        context.Response.Body = stream;

        try
        {
            await next(context);
            await stream.CompleteAsync(context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            outcome = CompressionMetricOutcome.Cancelled;
            throw;
        }
        catch
        {
            outcome = CompressionMetricOutcome.Faulted;
            throw;
        }
        finally
        {
            context.Response.Body = original;

            try
            {
                await stream.DisposeAsync();
            }
            catch (OperationCanceledException)
            {
                outcome = CompressionMetricOutcome.Cancelled;
                throw;
            }
            catch
            {
                outcome = CompressionMetricOutcome.Faulted;
                throw;
            }
            finally
            {
                _metrics?.Record(routeId, stream.SelectedEncoding, outcome, stream.InputBytes, stream.OutputBytes, stream.CodecDuration);
            }
        }
    }

    /// <summary>
    /// Selects encoding from the available choices.
    /// </summary>
    /// <param name="values">The values used for compression.</param>
    /// <param name="allowedEncodings">The allowed encodings used for compression.</param>
    private static string? SelectEncoding(string?[] values, string[]? allowedEncodings)
    {
        if (!HasValidQualities(values) || !StringWithQualityHeaderValue.TryParseStrictList(values.Select(v => v ?? "").ToArray(), out var parsed))
        {
            return null;
        }

        double Quality(string encoding)
        {
            var exact = parsed.Where(p => p.Value.Equals(encoding, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (exact.Length > 0)
            {
                return exact.Min(p => p.Quality ?? 1);
            }

            return parsed.Where(p => p.Value == "*").Select(p => p.Quality ?? 1).DefaultIfEmpty(0).Min();
        }
        var br = allowedEncodings == null || allowedEncodings.Contains("br", StringComparer.Ordinal) ? Quality("br") : 0;
        var gzip = allowedEncodings == null || allowedEncodings.Contains("gzip", StringComparer.Ordinal) ? Quality("gzip") : 0;
        return br > 0 && br >= gzip ? "br" : gzip > 0 ? "gzip" : null;
    }

    /// <summary>
    /// Checks for the presence of valid qualities.
    /// </summary>
    /// <param name="values">The values used for compression.</param>
    private static bool HasValidQualities(string?[] values)
    {
        // RFC 9110 qvalues allow 0..1 and at most three decimal places.
        // The framework numeric parser accepts additional precision, so check the original tokens too.
        foreach (var value in values)
        {
            foreach (var item in (value ?? "").Split(','))
            {
                var parts = item.Split(';', StringSplitOptions.TrimEntries);
                if (parts.Length == 1)
                {
                    continue;
                }

                if (parts.Length != 2 || !parts[1].StartsWith("q=", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var quality = parts[1].AsSpan(2);
                if (quality.Length == 0 || quality[0] is not ('0' or '1'))
                {
                    return false;
                }

                if (quality.Length == 1)
                {
                    continue;
                }

                if (quality.Length > 5 || quality[1] != '.')
                {
                    return false;
                }

                foreach (var digit in quality[2..])
                {
                    if (digit is < '0' or > '9' || (quality[0] == '1' && digit != '0'))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Checks whether the operation can compress.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="config">The config used for compression.</param>
    internal static bool CanCompress(HttpContext context, CompressionExecutionConfig config) =>
        !context.Response.HasStarted && context.Response.StatusCode is >= 200 and < 300 and not 204 and not 205 &&
        !context.Response.Headers.ContainsKey("Content-Encoding") && !context.Response.Headers.ContainsKey("Content-Range") &&
        !HasNoTransform(context.Response.Headers) &&
        config.MimeTypes.Any(t => t.Equals(context.Response.ContentType?.Split(';')[0].Trim(), StringComparison.OrdinalIgnoreCase)) &&
        (context.Response.ContentLength == null || context.Response.ContentLength >= config.MinResponseSize);

    /// <summary>
    /// Checks for the presence of no transform.
    /// </summary>
    /// <param name="headers">The HTTP headers used for this operation.</param>
    private static bool HasNoTransform(IHeaderDictionary headers) =>
        headers.TryGetValue("Cache-Control", out var value) &&
        (!CacheControlHeaderValue.TryParse(value.ToString(), out var control) || control.NoTransform);

    /// <summary>
    /// Handles append vary.
    /// </summary>
    /// <param name="headers">The HTTP headers used for this operation.</param>
    private static void AppendVary(IHeaderDictionary headers)
    {
        var vary = headers.Vary.ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!vary.Any(v => v == "*" || v.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase)))
        {
            headers.Append("Vary", "Accept-Encoding");
        }
    }

    /// <summary>
    /// Chooses whether to compress a response before writing the buffered prefix and remaining body.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="destination">The stream that receives the output.</param>
    /// <param name="config">The config included in this compression write stream.</param>
    /// <param name="encoding">The encoding included in this compression write stream.</param>
    /// <param name="time">The clock used to measure time and schedule delays.</param>
    private sealed class CompressionWriteStream(HttpContext context, Stream destination, CompressionExecutionConfig config, string? encoding, TimeProvider time) : Stream
    {
        // Unknown-length responses never require more than 64 KiB of prefix storage.
        private byte[]? _prefix;
        private int _count;
        private Stream? _output;
        private bool _completed;
        private bool _compressed;
        private long _codecTicks;
        private readonly MeasuredDestination _measured = new(destination, time);
        public long InputBytes { get; private set; }
        public long OutputBytes => _measured.Bytes;
        public string SelectedEncoding => _compressed ? encoding! : "identity";
        public TimeSpan CodecDuration => TimeSpan.FromTicks(_codecTicks);

        /// <summary>
        /// Selects compression write stream from the available choices.
        /// </summary>
        /// <param name="compress">The compress used for compression write stream.</param>
        /// <param name="token">A token that cancels the operation.</param>
        private async ValueTask SelectAsync(bool compress, CancellationToken token)
        {
            if (compress)
            {
                context.Response.Headers.ContentEncoding = encoding;
                context.Response.ContentLength = null;
                // A strong entity tag identifies the original representation only.
                var etag = context.Response.Headers.ETag.ToString();
                if (etag.Length > 0 && !etag.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.Headers.ETag = "W/" + etag;
                }

                var configuredLevel = (encoding == "br" ? config.BrotliCompressionLevel : config.GzipCompressionLevel) ?? config.CompressionLevel;
                var level = configuredLevel switch { "Fastest" => CompressionLevel.Fastest, "NoCompression" => CompressionLevel.NoCompression, _ => CompressionLevel.Optimal };
                var started = time.GetTimestamp();
                _compressed = true;

                try
                {
                    _output = encoding == "br" ? new BrotliStream(_measured, level, true) : new GZipStream(_measured, level, true);
                }
                finally
                {
                    _codecTicks += time.GetElapsedTime(started).Ticks;
                }
            }
            else
            {
                _output = _measured;
            }

            if (_count > 0)
            {
                await WriteOutputAsync(_prefix!.AsMemory(0, _count), token);
            }

            _prefix = null;
            _count = 0;
        }

        /// <summary>
        /// Writes the supplied bytes through the compression write stream stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="cancellationToken">A token that cancels the write.</param>
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_completed, this);
            if (buffer.IsEmpty)
            {
                return;
            }

            if (_output == null)
            {
                if (encoding == null || !CanCompress(context, config))
                {
                    await SelectAsync(false, cancellationToken);
                }
                else if (context.Response.ContentLength == null && config.MinResponseSize > 64 * 1024)
                {
                    await SelectAsync(false, cancellationToken);
                }
                else if (context.Response.ContentLength != null || (long)_count + buffer.Length >= config.MinResponseSize)
                {
                    await SelectAsync(true, cancellationToken);
                }
                else
                {
                    _prefix ??= new byte[Math.Max(1, config.MinResponseSize)];
                    buffer.CopyTo(_prefix.AsMemory(_count));
                    _count += buffer.Length;
                    InputBytes += buffer.Length;
                    return;
                }
            }
            await WriteOutputAsync(buffer, cancellationToken);
            InputBytes += buffer.Length;
            if (config.FlushAfterWrite && _compressed)
            {
                await FlushAsync(cancellationToken);
            }
        }

        /// <summary>
        /// Writes output to the supplied destination.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="token">A token that cancels the write.</param>
        private async ValueTask WriteOutputAsync(ReadOnlyMemory<byte> buffer, CancellationToken token)
        {
            var started = time.GetTimestamp();
            var destinationTicks = _measured.ElapsedTicks;

            try
            {
                await _output!.WriteAsync(buffer, token);
            }
            finally
            {
                AddCodecTime(started, destinationTicks);
            }
        }

        /// <summary>
        /// Adds codec time to the current configuration or collection.
        /// </summary>
        /// <param name="started">The started used for compression write stream.</param>
        /// <param name="destinationTicks">The destination ticks used for compression write stream.</param>
        private void AddCodecTime(long started, long destinationTicks)
        {
            if (_compressed)
            {
                _codecTicks += Math.Max(0, time.GetElapsedTime(started).Ticks - (_measured.ElapsedTicks - destinationTicks));
            }
        }

        /// <summary>
        /// Releases resources held by output.
        /// </summary>
        private async ValueTask DisposeOutputAsync()
        {
            var started = time.GetTimestamp();
            var destinationTicks = _measured.ElapsedTicks;

            try
            {
                await _output!.DisposeAsync();
            }
            finally
            {
                AddCodecTime(started, destinationTicks);
            }
        }

        /// <summary>
        /// Handles complete compression write stream.
        /// </summary>
        /// <param name="token">A token that cancels the operation.</param>
        public async Task CompleteAsync(CancellationToken token)
        {
            if (_completed)
            {
                return;
            }

            token.ThrowIfCancellationRequested();
            if (_output == null)
            {
                await SelectAsync(false, token);
            }

            _completed = true;
            if (_compressed)
            {
                await DisposeOutputAsync();
            }
        }

        /// <summary>
        /// Flushes pending writes from the compression write stream stream.
        /// </summary>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            // Flush must not wait for the minimum size, including event streams.
            if (_output == null)
            {
                await SelectAsync(encoding != null && context.Response.ContentLength is > 0 && CanCompress(context, config), cancellationToken);
            }

            var started = time.GetTimestamp();
            var destinationTicks = _measured.ElapsedTicks;

            try
            {
                await _output!.FlushAsync(cancellationToken);
            }
            finally
            {
                AddCodecTime(started, destinationTicks);
            }
        }

        /// <summary>
        /// Flushes pending writes from the compression write stream stream.
        /// </summary>
        public override void Flush() => FlushAsync(context.RequestAborted).GetAwaiter().GetResult();

        /// <summary>
        /// Writes the supplied bytes through the compression write stream stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="offset">The zero-based index of the first byte to write.</param>
        /// <param name="count">The number of bytes to write from the buffer.</param>
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count), context.RequestAborted).AsTask().GetAwaiter().GetResult();

        /// <summary>
        /// Writes the supplied bytes through the compression write stream stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="offset">The zero-based index of the first byte to write.</param>
        /// <param name="count">The number of bytes to write from the buffer.</param>
        /// <param name="cancellationToken">A token that cancels the write.</param>
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        /// <summary>
        /// Releases the resources owned by compression write stream.
        /// </summary>
        public override async ValueTask DisposeAsync()
        {
            _prefix = null;
            if (!_completed && _output != null && _compressed)
            {
                _completed = true;
                await DisposeOutputAsync();
            }
            GC.SuppressFinalize(this);
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>
        /// Rejects attempts to read because this type does not support that operation.
        /// </summary>
        /// <param name="buffer">The buffer that receives the bytes read.</param>
        /// <param name="offset">The zero-based index where the first byte is stored.</param>
        /// <param name="count">The maximum number of bytes to read.</param>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>
        /// Rejects attempts to seek because this type does not support that operation.
        /// </summary>
        /// <param name="offset">The offset used for compression write stream.</param>
        /// <param name="origin">The origin used for compression write stream.</param>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>
        /// Rejects attempts to set length because this type does not support that operation.
        /// </summary>
        /// <param name="value">The value used for compression write stream.</param>
        public override void SetLength(long value) => throw new NotSupportedException();
    }
    // Counts completed application writes, including codec trailers. It never owns the destination.
    /// <summary>
    /// Adapts stream operations for measured destination.
    /// </summary>
    /// <param name="destination">The stream that receives the output.</param>
    /// <param name="time">The clock used to measure time and schedule delays.</param>
    private sealed class MeasuredDestination(Stream destination, TimeProvider time) : Stream
    {
        public long Bytes { get; private set; }
        public long ElapsedTicks { get; private set; }

        /// <summary>
        /// Writes the supplied bytes through the measured destination stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="cancellationToken">A token that cancels the write.</param>
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var started = time.GetTimestamp();

            try
            {
                await destination.WriteAsync(buffer, cancellationToken);
                Bytes += buffer.Length;
            }
            finally
            {
                ElapsedTicks += time.GetElapsedTime(started).Ticks;
            }
        }

        /// <summary>
        /// Writes the supplied bytes through the measured destination stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="offset">The zero-based index of the first byte to write.</param>
        /// <param name="count">The number of bytes to write from the buffer.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            var started = time.GetTimestamp();

            try
            {
                destination.Write(buffer, offset, count);
                Bytes += count;
            }
            finally
            {
                ElapsedTicks += time.GetElapsedTime(started).Ticks;
            }
        }

        /// <summary>
        /// Writes the supplied bytes through the measured destination stream.
        /// </summary>
        /// <param name="buffer">The buffer that supplies the bytes to write.</param>
        /// <param name="offset">The zero-based index of the first byte to write.</param>
        /// <param name="count">The number of bytes to write from the buffer.</param>
        /// <param name="cancellationToken">A token that cancels the write.</param>
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        /// <summary>
        /// Flushes pending writes from the measured destination stream.
        /// </summary>
        public override void Flush()
        {
            var started = time.GetTimestamp();

            try
            {
                destination.Flush();
            }
            finally
            {
                ElapsedTicks += time.GetElapsedTime(started).Ticks;
            }
        }

        /// <summary>
        /// Flushes pending writes from the measured destination stream.
        /// </summary>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            var started = time.GetTimestamp();

            try
            {
                await destination.FlushAsync(cancellationToken);
            }
            finally
            {
                ElapsedTicks += time.GetElapsedTime(started).Ticks;
            }
        }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => destination.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>
        /// Rejects attempts to read because this type does not support that operation.
        /// </summary>
        /// <param name="buffer">The buffer that receives the bytes read.</param>
        /// <param name="offset">The zero-based index where the first byte is stored.</param>
        /// <param name="count">The maximum number of bytes to read.</param>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>
        /// Rejects attempts to seek because this type does not support that operation.
        /// </summary>
        /// <param name="offset">The offset used for measured destination.</param>
        /// <param name="origin">The origin used for measured destination.</param>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>
        /// Rejects attempts to set length because this type does not support that operation.
        /// </summary>
        /// <param name="value">The value used for measured destination.</param>
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

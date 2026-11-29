using Microsoft.IO;

namespace Wafish.Plugin.ProxyLog.Services;

/// <summary>
/// TeeStream captures response body while forwarding to the original response stream.
/// Uses RecyclableMemoryStreamManager to eliminate LOH fragmentation.
/// </summary>
public sealed class TeeResponseCaptureStream : Stream
{
    private readonly Stream _inner;
    private readonly int _limitBytes;
    private int _capturedBytes;

    /// <summary>
    /// Creates an instance of <see cref="TeeResponseCaptureStream"/> with the supplied inputs.
    /// </summary>
    /// <param name="inner">The inner used for tee response capture stream.</param>
    /// <param name="limitBytes">The limit bytes used for tee response capture stream.</param>
    /// <param name="manager">The manager used for tee response capture stream.</param>
    public TeeResponseCaptureStream(Stream inner, int limitBytes, RecyclableMemoryStreamManager manager)
    {
        _inner = inner;
        _limitBytes = Math.Max(0, limitBytes);
        CapturedBody = manager.GetStream("TeeResponseCapture", Math.Min(_limitBytes, 64 * 1024));
    }

    public Stream CapturedBody { get; }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }

    /// <summary>
    /// Flushes pending writes from the tee response capture stream stream.
    /// </summary>
    public override void Flush() => _inner.Flush();

    /// <summary>
    /// Flushes pending writes from the tee response capture stream stream.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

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
    /// <param name="offset">The offset used for tee response capture stream.</param>
    /// <param name="origin">The origin used for tee response capture stream.</param>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>
    /// Changes the length of the tee response capture stream stream.
    /// </summary>
    /// <param name="value">The value used for tee response capture stream.</param>
    public override void SetLength(long value) => _inner.SetLength(value);

    /// <summary>
    /// Writes the supplied bytes through the tee response capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="offset">The zero-based index of the first byte to write.</param>
    /// <param name="count">The number of bytes to write from the buffer.</param>
    public override void Write(byte[] buffer, int offset, int count)
    {
        Capture(buffer.AsSpan(offset, count));
        _inner.Write(buffer, offset, count);
    }

    /// <summary>
    /// Writes the supplied bytes through the tee response capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Capture(buffer);
        _inner.Write(buffer);
    }

    /// <summary>
    /// Writes the supplied bytes through the tee response capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Capture(buffer.Span);
        await _inner.WriteAsync(buffer, cancellationToken);
    }

    /// <summary>
    /// Writes the supplied bytes through the tee response capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="offset">The zero-based index of the first byte to write.</param>
    /// <param name="count">The number of bytes to write from the buffer.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Capture(buffer.AsSpan(offset, count));
        return _inner.WriteAsync(buffer, offset, count, cancellationToken);
    }

    /// <summary>
    /// Captures tee response capture stream for later use.
    /// </summary>
    /// <param name="buffer">The buffer used for tee response capture stream.</param>
    private void Capture(ReadOnlySpan<byte> buffer)
    {
        if (_capturedBytes >= _limitBytes || buffer.Length == 0)
        {
            return;
        }

        var remaining = _limitBytes - _capturedBytes;
        var bytesToCapture = Math.Min(remaining, buffer.Length);
        CapturedBody.Write(buffer[..bytesToCapture]);
        _capturedBytes += bytesToCapture;
    }

    /// <summary>
    /// Releases resources held by tee response capture stream according to the disposal mode.
    /// </summary>
    /// <param name="disposing">Whether to release managed resources as part of disposal.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CapturedBody.Dispose();
        }

        base.Dispose(disposing);
    }
}

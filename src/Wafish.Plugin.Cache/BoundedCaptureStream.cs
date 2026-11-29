namespace Wafish.Plugin.Cache;

/// <summary>
/// Streams every byte immediately. Capture stops and releases its budget on overflow.
/// </summary>
/// <param name="destination">The stream that receives the output.</param>
/// <param name="capture">The capture included in this bounded capture stream.</param>
internal sealed class BoundedCaptureStream(Stream destination, ResponseCacheStore.Capture capture) : Stream
{
    public int CapturedLength { get; private set; }
    public bool Complete => capture.Buffer != null;

    /// <summary>
    /// Captures bounded capture stream for later use.
    /// </summary>
    /// <param name="data">The data used for bounded capture stream.</param>
    private void Capture(ReadOnlySpan<byte> data)
    {
        if (capture.Buffer is not { } buffer)
        {
            return;
        }

        if (data.Length > buffer.Length - CapturedLength)
        {
            capture.Dispose();
            return;
        }
        data.CopyTo(buffer.AsSpan(CapturedLength));
        CapturedLength += data.Length;
    }

    /// <summary>
    /// Writes the supplied bytes through the bounded capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="offset">The zero-based index of the first byte to write.</param>
    /// <param name="count">The number of bytes to write from the buffer.</param>
    public override void Write(byte[] buffer, int offset, int count)
    {
        destination.Write(buffer, offset, count);
        Capture(buffer.AsSpan(offset, count));
    }

    /// <summary>
    /// Writes the supplied bytes through the bounded capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        destination.Write(buffer);
        Capture(buffer);
    }

    /// <summary>
    /// Writes the supplied bytes through the bounded capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await destination.WriteAsync(buffer, cancellationToken);
        Capture(buffer.Span);
    }

    /// <summary>
    /// Writes the supplied bytes through the bounded capture stream stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="offset">The zero-based index of the first byte to write.</param>
    /// <param name="count">The number of bytes to write from the buffer.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>
    /// Flushes pending writes from the bounded capture stream stream.
    /// </summary>
    public override void Flush() => destination.Flush();

    /// <summary>
    /// Flushes pending writes from the bounded capture stream stream.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public override Task FlushAsync(CancellationToken cancellationToken) => destination.FlushAsync(cancellationToken);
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
    /// <param name="offset">The offset used for bounded capture stream.</param>
    /// <param name="origin">The origin used for bounded capture stream.</param>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>
    /// Rejects attempts to set length because this type does not support that operation.
    /// </summary>
    /// <param name="value">The value used for bounded capture stream.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
}

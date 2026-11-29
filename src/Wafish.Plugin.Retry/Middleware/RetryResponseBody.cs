using System.IO.Pipelines;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Wafish.Plugin.Retry;

/// <summary>
/// Buffers only retryable failures. Flush, start, completion, and overflow commit the response.
/// </summary>
internal sealed class RetryResponseBody : Stream, IHttpResponseBodyFeature
{
    internal const int Limit = 64 * 1024;
    private readonly HttpContext _context;
    private readonly IHttpResponseBodyFeature _original;
    private readonly Func<int, bool> _canBuffer;
    private byte[]? _buffer;
    private int _count;
    private PipeWriter? _writer;
    private bool _bufferingDisabled;
    public bool Committed { get; private set; }

    /// <summary>
    /// Creates an instance of <see cref="RetryResponseBody"/> with the supplied inputs.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="original">The original used for retry response body.</param>
    /// <param name="canBuffer">The can buffer used for retry response body.</param>
    public RetryResponseBody(HttpContext context, IHttpResponseBodyFeature original, Func<int, bool> canBuffer)
        => (_context, _original, _canBuffer) = (context, original, canBuffer);

    Stream IHttpResponseBodyFeature.Stream => this;
    public PipeWriter Writer => _writer ??= PipeWriter.Create(this, new StreamPipeWriterOptions(leaveOpen: true));

    /// <summary>
    /// Commits retry response body so callers can use the new state.
    /// </summary>
    /// <param name="token">A token that cancels the operation.</param>
    public async Task CommitAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Committed = true;
        if (_count > 0)
        {
            await _original.Stream.WriteAsync(_buffer!.AsMemory(0, _count), token);
            _count = 0;
        }
        _buffer = null;
    }

    /// <summary>
    /// Writes the supplied bytes through the retry response body stream.
    /// </summary>
    /// <param name="bytes">The bytes used for retry response body.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes.IsEmpty)
        {
            return;
        }

        if (!Committed && !_bufferingDisabled && !_context.Response.HasStarted && _canBuffer(_context.Response.StatusCode) && bytes.Length <= Limit - _count)
        {
            _buffer ??= new byte[Limit];
            bytes.CopyTo(_buffer.AsMemory(_count));
            _count += bytes.Length;
            return;
        }
        await CommitAsync(cancellationToken);
        await _original.Stream.WriteAsync(bytes, cancellationToken);
    }

    /// <summary>
    /// Flushes pending writes from the retry response body stream.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        await CommitAsync(cancellationToken);
        await _original.Stream.FlushAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await CommitAsync(cancellationToken);
        await _original.StartAsync(cancellationToken);
    }

    /// <summary>
    /// Handles finish retry response body.
    /// </summary>
    /// <param name="token">A token that cancels the operation.</param>
    public async Task FinishAsync(CancellationToken token)
    {
        if (_writer != null)
        {
            await _writer.FlushAsync(token);
        }
    }

    /// <inheritdoc/>
    public async Task CompleteAsync()
    {
        if (_writer != null)
        {
            await _writer.FlushAsync(_context.RequestAborted);
        }

        await CommitAsync(_context.RequestAborted);
        await _original.CompleteAsync();
    }

    /// <inheritdoc/>
    public void DisableBuffering()
    {
        // Commit on the next asynchronous write or flush, including any retained prefix.
        _bufferingDisabled = true;
        _original.DisableBuffering();
    }

    /// <inheritdoc/>
    public async Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default)
    {
        await CommitAsync(cancellationToken);
        await _original.SendFileAsync(path, offset, count, cancellationToken);
    }

    /// <summary>
    /// Releases resources held by retry response body according to the disposal mode.
    /// </summary>
    /// <param name="disposing">Whether to release managed resources as part of disposal.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _writer?.Complete(new OperationCanceledException("Retry capture ended"));
            _buffer = null;
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Writes the supplied bytes through the retry response body stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="offset">The zero-based index of the first byte to write.</param>
    /// <param name="count">The number of bytes to write from the buffer.</param>
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count), _context.RequestAborted).AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Writes the supplied bytes through the retry response body stream.
    /// </summary>
    /// <param name="buffer">The buffer that supplies the bytes to write.</param>
    /// <param name="offset">The zero-based index of the first byte to write.</param>
    /// <param name="count">The number of bytes to write from the buffer.</param>
    /// <param name="cancellationToken">A token that cancels the write.</param>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>
    /// Flushes pending writes from the retry response body stream.
    /// </summary>
    public override void Flush() => FlushAsync(_context.RequestAborted).GetAwaiter().GetResult();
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
    /// <param name="offset">The offset used for retry response body.</param>
    /// <param name="origin">The origin used for retry response body.</param>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>
    /// Rejects attempts to set length because this type does not support that operation.
    /// </summary>
    /// <param name="value">The value used for retry response body.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
}

namespace Wafish.Plugin.Aggregation;

/// <summary>
/// Shared process admission limits. Reservations include both response buffers and returned byte arrays.
/// </summary>
public sealed class AggregationAdmission
{
    public const int MaxActive = 16;
    public const long MaxBufferBytes = 64L * 1024 * 1024;
    private readonly object _gate = new();
    private int _active;
    private long _bytes;

    /// <summary>
    /// Attempts to acquire and reports whether it succeeds.
    /// </summary>
    /// <param name="bytes">The bytes used for aggregation admission.</param>
    public IDisposable? TryAcquire(long bytes)
    {
        lock (_gate)
        {
            if (bytes <= 0 || bytes > MaxBufferBytes || _active >= MaxActive || bytes > MaxBufferBytes - _bytes)
            {
                return null;
            }

            _active++;
            _bytes += bytes;
            return new Reservation(this, bytes);
        }
    }

    /// <summary>
    /// Holds capacity for the aggregation admission until the caller releases it.
    /// </summary>
    /// <param name="owner">The owner included in this reservation.</param>
    /// <param name="bytes">The bytes included in this reservation.</param>
    private sealed class Reservation(AggregationAdmission owner, long bytes) : IDisposable
    {
        private int _disposed;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (owner._gate)
            {
                owner._active--;
                owner._bytes -= bytes;
            }
        }
    }
}

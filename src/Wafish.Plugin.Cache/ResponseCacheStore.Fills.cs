namespace Wafish.Plugin.Cache;

public sealed partial class ResponseCacheStore
{
    private const int MaximumFills = 256;
    private const int MaximumWaiters = 1024;
    private readonly Dictionary<string, TaskCompletionSource> _fills = new(StringComparer.Ordinal);
    private int _waiters;
    internal TimeProvider Clock => timeProvider;
    internal (int Owners, int Waiters) FillCounts
    {
        get
        {
            lock (_sync)
                return (_fills.Count, _waiters);
        }
    }

    /// <summary>
    /// Handles join fill.
    /// </summary>
    /// <param name="key">The key used for response cache store.</param>
    internal FillLease? JoinFill(string key)
    {
        lock (_sync)
        {
            if (_fills.TryGetValue(key, out var existing))
            {
                if (_waiters >= MaximumWaiters)
                {
                    return null;
                }

                _waiters++;
                return new(this, key, existing, false);
            }
            if (_fills.Count >= MaximumFills)
            {
                return null;
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _fills.Add(key, completion);
            return new(this, key, completion, true);
        }
    }

    /// <summary>
    /// Tracks ownership of a cache fill and lets other requests wait for it.
    /// </summary>
    /// <param name="store">The store that maintains response cache data.</param>
    /// <param name="key">The key included in this fill lease.</param>
    /// <param name="completion">The completion included in this fill lease.</param>
    /// <param name="owner">The owner included in this fill lease.</param>
    internal sealed class FillLease(ResponseCacheStore store, string key, TaskCompletionSource completion, bool owner) : IDisposable
    {
        private int _disposed;
        public bool IsOwner => owner;
        public Task Completion => completion.Task;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (store._sync)
            {
                if (!owner)
                {
                    store._waiters--;
                    return;
                }
                store._fills.Remove(key);
                completion.TrySetResult();
            }
        }
    }
}

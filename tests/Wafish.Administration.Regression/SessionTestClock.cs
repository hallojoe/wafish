/// <summary>
/// Provides a controlled clock for session test clock checks.
/// </summary>
internal sealed class SessionTestClock : TimeProvider
{
    private long _ticks;
    private DateTimeOffset _utc = DateTimeOffset.UtcNow;
    private readonly List<SessionTimer> _timers = [];
    private readonly object _gate = new();
    public int TimerCount
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count;
            }
        }
    }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>
    /// Returns timestamp for the current operation.
    /// </summary>
    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _ticks;
        }
    }

    /// <summary>
    /// Returns UTC now for the current operation.
    /// </summary>
    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utc;
        }
    }

    /// <summary>
    /// Adjusts the time used by UTC.
    /// </summary>
    /// <param name="duration">The duration used for session test clock.</param>
    public void ShiftUtc(TimeSpan duration)
    {
        lock (_gate)
        {
            _utc += duration;
        }
    }

    /// <summary>
    /// Moves the session test clock clock forward by the supplied interval.
    /// </summary>
    /// <param name="duration">The duration used for session test clock.</param>
    public void Advance(TimeSpan duration)
    {
        SessionTimer[] timers;
        lock (_gate)
        {
            _ticks += duration.Ticks;
            _utc += duration;
            timers = _timers.ToArray();
        }

        foreach (var timer in timers)
        {
            timer.Fire();
        }
    }

    /// <summary>
    /// Creates timer from the supplied inputs.
    /// </summary>
    /// <param name="callback">The callback used for session test clock.</param>
    /// <param name="state">The state used for session test clock.</param>
    /// <param name="dueTime">The due time used for session test clock.</param>
    /// <param name="period">The period used for session test clock.</param>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            var timer = new SessionTimer(this, callback, state);
            _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }
    }

    /// <summary>
    /// Coordinates session timer operations for the test host.
    /// </summary>
    /// <param name="clock">The clock included in this session timer.</param>
    /// <param name="callback">The callback included in this session timer.</param>
    /// <param name="state">The state included in this session timer.</param>
    private sealed class SessionTimer(SessionTestClock clock, TimerCallback callback, object? state) : ITimer
    {
        private long _due = long.MaxValue, _period;

        /// <inheritdoc/>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock._ticks + dueTime.Ticks;
                _period = period.Ticks;
                return true;
            }
        }

        /// <summary>
        /// Handles fire session timer.
        /// </summary>
        public void Fire()
        {
            lock (clock._gate)
            {
                if (_due > clock._ticks)
                {
                    return;
                }

                _due = _period > 0 ? clock._ticks + _period : long.MaxValue;
            }

            callback(state);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            lock (clock._gate)
            {
                _due = long.MaxValue;
                clock._timers.Remove(this);
            }
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

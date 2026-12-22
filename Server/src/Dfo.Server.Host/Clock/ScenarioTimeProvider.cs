
namespace Dfo.Server.Host.Clock;

/// <summary>A Host-local clock whose wall time and elapsed time share the same forward-only timeline.</summary>
internal sealed class ScenarioTimeProvider : TimeProvider, IDisposable
{
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly object gate = new();
    private readonly HashSet<ScenarioTimer> timers = [];
    private readonly ITimer wake;
    private readonly long initialUtcTicks;
    private readonly long limit;
    private long anchor;
    private long realAnchor = System.GetTimestamp();
    private bool paused;
    private bool stopped;

    public ScenarioTimeProvider(DateTimeOffset initial, bool paused)
    {
        initialUtcTicks = initial.UtcTicks;
        limit = DateTimeOffset.MaxValue.UtcTicks - initialUtcTicks;
        this.paused = paused;
        wake = System.CreateTimer(static state => ((ScenarioTimeProvider)state!).Wake(), this,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (gate) return Elapsed(System.GetTimestamp());
    }

    public override DateTimeOffset GetUtcNow() => new(initialUtcTicks + GetTimestamp(), TimeSpan.Zero);

    public ClockSnapshot Read()
    {
        lock (gate) return Snapshot(Elapsed(System.GetTimestamp()));
    }

    public ClockSnapshot Set(DateTimeOffset utc) => Move(utc.UtcTicks - initialUtcTicks, relative: false);
    public ClockSnapshot Advance(TimeSpan amount) => Move(amount.Ticks, relative: true);

    public ClockSnapshot SetPaused(bool value)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(stopped, this);
            var realNow = System.GetTimestamp();
            anchor = Elapsed(realNow);
            realAnchor = realNow;
            paused = value;
            Refresh(anchor);
            return Snapshot(anchor);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ScenarioTimer(this, callback, state);
        if (!timer.Change(dueTime, period)) throw new ObjectDisposedException(nameof(ScenarioTimeProvider));
        return timer;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (stopped) return;
            anchor = Elapsed(System.GetTimestamp());
            paused = true;
            stopped = true;
            timers.Clear();
            wake.Dispose();
        }
    }

    private long Elapsed(long realNow) => paused ? anchor
        : anchor + Math.Min(limit - anchor, System.GetElapsedTime(realAnchor, realNow).Ticks);

    private ClockSnapshot Snapshot(long elapsed) => new(new(initialUtcTicks + elapsed, TimeSpan.Zero), paused);

    private ClockSnapshot Move(long ticks, bool relative)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(stopped, this);
            var realNow = System.GetTimestamp();
            var current = Elapsed(realNow);
            if (relative ? ticks < 0 : ticks < current)
                throw new ArgumentOutOfRangeException(nameof(ticks), "Scenario time cannot move backward.");
            if (relative ? ticks > limit - current : ticks > limit)
                throw new ArgumentOutOfRangeException(nameof(ticks), "The requested scenario time is out of range.");
            anchor = relative ? current + ticks : ticks;
            realAnchor = realNow;
            Refresh(anchor);
            return Snapshot(anchor);
        }
    }

    private void Wake()
    {
        lock (gate)
        {
            if (!stopped) Refresh(Elapsed(System.GetTimestamp()));
        }
    }

    // Called after every change to the virtual timeline or to the set of armed timers.
    private void Refresh(long elapsed)
    {
        long? next = null;
        foreach (var timer in timers)
        {
            if (timer.Due <= elapsed)
            {
                timer.Queue();
                // Preserve cadence and skip all intermediate ticks in one calculation.
                timer.Due = timer.Period > 0
                    ? elapsed + timer.Period - (elapsed - timer.Due) % timer.Period
                    : null;
            }

            if (timer.Due is long due && (next is null || due < next)) next = due;
        }

        timers.RemoveWhere(static timer => timer.Due is null);
        var delay = !paused && next <= limit
            ? TimeSpan.FromMilliseconds(Math.Min(MaxTimerDelay.TotalMilliseconds,
                Math.Ceiling((next!.Value - elapsed) / (double)TimeSpan.TicksPerMillisecond)))
            : Timeout.InfiniteTimeSpan;
        wake.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private sealed class ScenarioTimer(ScenarioTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private readonly ExecutionContext? context = ExecutionContext.Capture();
        private bool disposed;
        private long version;
        private long? queuedVersion;
        private bool workerScheduled;
        private TaskCompletionSource? running;
        public long? Due { get; set; }
        public long Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Validate(dueTime, nameof(dueTime));
            Validate(period, nameof(period));

            lock (owner.gate)
            {
                if (disposed || owner.stopped) return false;
                var elapsed = owner.Elapsed(System.GetTimestamp());
                version++;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : elapsed + dueTime.Ticks;
                Period = period.Ticks;
                if (Due.HasValue) owner.timers.Add(this);
                else owner.timers.Remove(this);
                owner.Refresh(elapsed);
                return true;
            }
        }

        public void Dispose()
        {
            lock (owner.gate) Disarm();
        }

        public ValueTask DisposeAsync()
        {
            lock (owner.gate)
            {
                Disarm();
                return running is null ? ValueTask.CompletedTask : new(running.Task);
            }
        }

        private void Disarm()
        {
            if (disposed) return;
            disposed = true;
            if (owner.timers.Remove(this) && !owner.stopped)
                owner.Refresh(owner.Elapsed(System.GetTimestamp()));
        }

        public void Queue()
        {
            if (queuedVersion == version) return;
            queuedVersion = version;
            if (!workerScheduled)
            {
                workerScheduled = true;
                QueueWorker();
            }
        }

        private void Dispatch()
        {
            TaskCompletionSource completion;
            lock (owner.gate)
            {
                var queued = queuedVersion;
                queuedVersion = null;
                if (disposed || owner.stopped || queued != version)
                {
                    workerScheduled = false;
                    return;
                }
                completion = running = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            try
            {
                if (context is null) callback(state);
                else ExecutionContext.Run(context, _ => callback(state), null);
            }
            finally
            {
                lock (owner.gate)
                {
                    running = null;
                    completion.SetResult();
                    workerScheduled = !disposed && !owner.stopped && queuedVersion.HasValue;
                    if (workerScheduled) QueueWorker();
                }
            }
        }

        private void QueueWorker() =>
            ThreadPool.UnsafeQueueUserWorkItem(static timer => timer.Dispatch(), this, preferLocal: false);

        private static void Validate(TimeSpan delay, string parameter)
        {
            if (delay != Timeout.InfiniteTimeSpan && (delay < TimeSpan.Zero || delay > MaxTimerDelay))
                throw new ArgumentOutOfRangeException(parameter);
        }
    }
}

internal sealed record ClockSnapshot(DateTimeOffset UtcNow, bool Paused);

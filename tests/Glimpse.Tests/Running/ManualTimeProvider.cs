using System.Diagnostics;

namespace Glimpse.Tests.Running;

// The clock only moves when a test advances it; DriveAsync advances it whenever the code under test is blocked in
// Task.Delay.
internal sealed class ManualTimeProvider : TimeProvider
{
    private static readonly DateTimeOffset Epoch = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly object _lock = new();
    private readonly List<FakeTimer> _timers = [];
    private DateTimeOffset _now = Epoch;
    private long _sequence;

    public TimeSpan Elapsed
    {
        get
        {
            lock (_lock)
            {
                return _now - Epoch;
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        DateTimeOffset target;
        lock (_lock)
        {
            target = _now + delta;
        }

        while (true)
        {
            FakeTimer? next;
            lock (_lock)
            {
                next = Next(target);
                if (next is null)
                {
                    _now = target;
                    return;
                }

                _now = next.Due;
                next.Fire();
            }

            next.Invoke();
        }
    }

    public async Task<T> DriveAsync<T>(Task<T> task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            TimeSpan? step = null;
            lock (_lock)
            {
                if (_timers.Any(t => t.IsDelay))
                {
                    step = Next(DateTimeOffset.MaxValue)!.Due - _now;
                }
            }

            if (step is { } s)
            {
                Advance(s);
            }
            else
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(10))
                {
                    throw new TimeoutException("The task neither completed nor waited for time.");
                }

                await Task.Delay(1);
            }
        }

        return await task;
    }

    public async Task WaitForDelayAsync()
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            lock (_lock)
            {
                if (_timers.Any(t => t.IsDelay))
                {
                    return;
                }
            }

            if (watch.Elapsed > TimeSpan.FromSeconds(10))
            {
                throw new TimeoutException("Nothing waited for time.");
            }

            await Task.Delay(1);
        }
    }

    private FakeTimer? Next(DateTimeOffset limit) =>
        _timers.Where(t => t.Due <= limit).OrderBy(t => t.Due).ThenBy(t => t.Sequence).FirstOrDefault();

    private sealed class FakeTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset Due { get; private set; }

        public long Sequence { get; private set; }

        public bool IsDelay => state is Task;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._lock)
            {
                owner._timers.Remove(this);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    Due = owner._now + dueTime;
                    Sequence = owner._sequence++;
                    owner._timers.Add(this);
                }
            }

            return true;
        }

        public void Fire() => owner._timers.Remove(this);

        public void Invoke() => callback(state);

        public void Dispose()
        {
            lock (owner._lock)
            {
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

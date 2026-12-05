using System.Diagnostics;

namespace LogiCoolJ.Hardware.Time;

/// <summary>Monotonic time source plus an awaitable delay, so gestures, ACK timeouts and the simulator share one injectable clock.</summary>
public interface IMonotonicClock
{
    /// <summary>Ticks per second of <see cref="Ticks"/>.</summary>
    long Frequency { get; }
    long Ticks { get; }
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public static class ClockExtensions
{
    public static long ToTicks(this IMonotonicClock clock, TimeSpan span) => ToTicks(span, clock.Frequency);
    public static long ToTicks(TimeSpan span, long frequency) =>
        span.Ticks * frequency / TimeSpan.TicksPerSecond;
    public static TimeSpan ToTimeSpan(this IMonotonicClock clock, long ticks) => ToTimeSpan(ticks, clock.Frequency);
    public static TimeSpan ToTimeSpan(long ticks, long frequency) =>
        TimeSpan.FromTicks((long)Math.Round((double)ticks * TimeSpan.TicksPerSecond / frequency));
}

/// <summary>Stopwatch-based production clock.</summary>
public sealed class SystemClock : IMonotonicClock
{
    public static SystemClock Instance { get; } = new();
    public long Frequency => Stopwatch.Frequency;
    public long Ticks => Stopwatch.GetTimestamp();
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, cancellationToken);
}

/// <summary>Deterministic clock: time moves only through <see cref="Advance"/>; delays complete when it passes them.</summary>
public sealed class ManualClock : IMonotonicClock
{
    private readonly object _gate = new();
    private readonly List<(long Due, TaskCompletionSource Tcs)> _timers = new();
    private long _ticks;

    public ManualClock(long startTicks = 0) => _ticks = startTicks;

    public long Frequency => TimeSpan.TicksPerSecond;

    public long Ticks { get { lock (_gate) return _ticks; } }

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled(cancellationToken);
        if (delay <= TimeSpan.Zero) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _timers.Add((_ticks + delay.Ticks, tcs));
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() =>
            {
                lock (_gate) _timers.RemoveAll(t => t.Tcs == tcs);
                tcs.TrySetCanceled(cancellationToken);
            });
        }
        return tcs.Task;
    }

    /// <summary>Moves time forward, completing due delays in due order.</summary>
    public void Advance(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed));
        long target;
        lock (_gate) target = _ticks + elapsed.Ticks;
        while (true)
        {
            TaskCompletionSource? due = null;
            lock (_gate)
            {
                var next = -1;
                for (var i = 0; i < _timers.Count; i++)
                    if (_timers[i].Due <= target && (next < 0 || _timers[i].Due < _timers[next].Due)) next = i;
                if (next >= 0)
                {
                    _ticks = Math.Max(_ticks, _timers[next].Due);
                    due = _timers[next].Tcs;
                    _timers.RemoveAt(next);
                }
                else
                {
                    _ticks = target;
                    return;
                }
            }
            due.TrySetResult();
        }
    }
}

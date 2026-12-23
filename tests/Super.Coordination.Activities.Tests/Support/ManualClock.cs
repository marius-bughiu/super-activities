namespace Super.Coordination.Activities.Tests;

/// <summary>Time that moves only on request, and only while the code under test waits for it.</summary>
internal sealed class ManualClock : Clock
{
    private readonly object _gate = new();
    private readonly List<(TimeSpan Due, TaskCompletionSource Done)> _timers = [];
    private TimeSpan _now = TimeSpan.FromHours(1);
    private int _started;

    /// <summary>Total number of timers. A higher number shows that the code continued.</summary>
    internal int Started => Volatile.Read(ref _started);

    internal override TimeSpan Now
    {
        get { lock (_gate) return _now; }
    }

    internal override Task Delay(TimeSpan time, CancellationToken cancellation)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (time > TimeSpan.Zero) _timers.Add((_now + time, done));
            else done.SetResult();
            _started++;
        }
        cancellation.Register(() =>
        {
            lock (_gate) _timers.RemoveAll(timer => timer.Done == done);
            done.TrySetCanceled(cancellation);
        });
        return done.Task;
    }

    /// <summary>
    /// Moves from timer to timer. Each step starts when the code waits for the given number of timers.
    /// Zero seconds run the timers that became due during a <see cref="Sleep"/>.
    /// </summary>
    internal async Task Advance(double seconds, int timers = 1)
    {
        var end = Now + TimeSpan.FromSeconds(seconds);
        do
        {
            await Parked(timers);
            lock (_gate)
            {
                var next = _timers.Min(timer => timer.Due);
                _now = next > end ? end : next > _now ? next : _now;
                foreach (var due in _timers.Where(timer => timer.Due <= _now).ToList())
                {
                    _timers.Remove(due);
                    due.Done.TrySetResult();
                }
            }
        }
        while (Now < end);
    }

    /// <summary>Moves the time without running timers, as after a machine slept.</summary>
    internal void Sleep(double seconds)
    {
        lock (_gate) _now += TimeSpan.FromSeconds(seconds);
    }

    internal Task Parked(int timers = 1) => Eventually(() =>
    {
        lock (_gate) return _timers.Count >= timers;
    });

    internal static async Task Eventually(Func<bool> condition)
    {
        for (var end = Environment.TickCount64 + 30_000; !condition(); await Task.Delay(1))
            if (Environment.TickCount64 > end) throw new TimeoutException("The expected state was not reached.");
    }
}

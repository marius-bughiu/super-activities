using System.Diagnostics;

namespace Super.Activities;

// Measures durations without following wall clock changes. Tests add a derived
// clock as a workflow extension to run timeouts without waiting.
internal class MonotonicClock
{
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    internal virtual TimeSpan Now => _watch.Elapsed;
}

using System.Diagnostics;

namespace Super.Siem.Activities;

/// <summary>
/// Reports the problems of one server, the same one only once per run. The Robot log can take its time or hang, and neither a
/// request nor the result of a batch may wait for it.
/// </summary>
/// <param name="name">Public name of the destination, such as Splunk.</param>
/// <param name="log">Writes to the Robot log of the run.</param>
internal sealed class DestinationLog(string name, Action<string, TraceEventType> log) : IDisposable
{
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    // The latest report. Each one follows the one before it.
    private Task _latest = Task.CompletedTask;

    /// <param name="problem">A fixed text that follows the name of the destination.</param>
    internal void Report(string problem)
    {
        lock (_reported)
            if (_reported.Add(problem))
                _latest = _latest.ContinueWith(_ => log($"{name} {problem}", TraceEventType.Warning), CancellationToken.None,
                    TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Ends when all reports until now are in the log.</summary>
    internal Task Written { get { lock (_reported) return _latest; } }

    /// <summary>The run can end with its sinks, so the reports come first. A log that hangs gets only a moment.</summary>
    public void Dispose() => Task.WaitAny([Written], 1000);
}

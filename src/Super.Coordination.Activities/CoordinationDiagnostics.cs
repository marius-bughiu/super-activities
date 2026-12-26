using System.Activities;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;
using TraceActivity = System.Diagnostics.Activity;

namespace Super.Coordination.Activities;

/// <summary>
/// Reports waits and lost leases to the Robot log and to System.Diagnostics listeners. A failing logger or
/// listener never affects the workflow. Listeners run synchronously on the workflow thread.
/// </summary>
internal sealed class CoordinationDiagnostics(string name)
{
    internal static readonly CoordinationDiagnostics Shared = new("Super.Coordination.Activities");
    private readonly object _gate = new();
    private ActivitySource? _source;
    private Histogram<double>? _waits;
    private Counter<long>? _losses;
    private Counter<long>? _transitions;

    /// <summary>Writes one line without the resource name, which can hold business data.</summary>
    internal static void Log(ActivityContext context, TraceEventType level, FormattableString text)
    {
        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            if (runtime?.HasFeature(ExecutorFeatureKeys.LogMessage) == true)
                runtime.LogMessage(new LogMessage
                {
                    EventType = level,
                    Message = "[Super.Coordination.Activities] " + FormattableString.Invariant(text)
                });
        }
        catch (Exception) { }
    }

    /// <summary>Reports the end of one attempt to enter, including its wait.</summary>
    internal void Waited(LeaseTarget target, string outcome, bool contended, int attempts, TimeSpan waited)
    {
        KeyValuePair<string, object?>[] tags =
        [
            new("coordination.primitive", target.Primitive),
            new("coordination.provider", target.ProviderName),
            new("coordination.outcome", outcome),
            new("coordination.contended", contended)
        ];
        Try(() =>
        {
            CreateInstruments();
            _waits!.Record(waited.TotalSeconds, tags);
        });
        // The hash and the attempts would create too many metric series.
        Trace("AcquireLease", target, waited, [.. tags, new("coordination.attempts", attempts)]);
    }

    /// <summary>Reports that this job changed the state of a circuit. Other jobs only see the new state.</summary>
    internal void Changed(LeaseTarget target, string state)
    {
        KeyValuePair<string, object?>[] tags =
            [new("coordination.provider", target.ProviderName), new("coordination.circuit.state", state)];
        Try(() =>
        {
            CreateInstruments();
            _transitions!.Add(1, tags);
        });
        Trace("ChangeCircuit", target, TimeSpan.Zero, tags);
    }

    private void Trace(string operation, LeaseTarget target, TimeSpan time, KeyValuePair<string, object?>[] tags)
    {
        var parent = TraceActivity.Current;
        Try(() =>
        {
            lock (_gate) _source ??= new ActivitySource(name);
            using var span = _source.StartActivity(operation, ActivityKind.Internal, parentContext: default,
                tags, startTime: DateTimeOffset.UtcNow - time);
            span?.SetTag("coordination.resource", ResourceKey.Short(target.Key));
        });
        // A listener that throws can leave the span in place.
        if (TraceActivity.Current != parent) TraceActivity.Current = parent;
    }

    /// <summary>Reports a lost lease or a release that the server did not confirm.</summary>
    internal void Ended(ActivityContext context, string activity, LeaseTarget target, (bool Held, string? Problem) end)
    {
        if (end.Held)
        {
            if (end.Problem is not null)
                Log(context, TraceEventType.Warning,
                    $"{activity} could not confirm the release of {target}. {end.Problem} Other jobs may wait until the server frees it.");
            return;
        }
        Log(context, TraceEventType.Warning, $"{activity} lost {target} before it was released. Another job may have entered.");
        Try(() =>
        {
            CreateInstruments();
            _losses!.Add(1, new("coordination.primitive", target.Primitive), new("coordination.provider", target.ProviderName));
        });
    }

    // Publish the instruments only when all of them exist, so a listener that fails once does not disable them.
    private void CreateInstruments()
    {
        lock (_gate)
        {
            if (_transitions is not null) return;
            var meter = new Meter(name);
            try
            {
                _waits = meter.CreateHistogram<double>("super.coordination.wait.duration", "s",
                    "Time from the start of the activity until the server granted or refused the resource.");
                _losses = meter.CreateCounter<long>("super.coordination.leases.lost", "{lease}",
                    "Leases that ended before the job released them.");
                _transitions = meter.CreateCounter<long>("super.coordination.circuit.transitions", "{transition}",
                    "Circuits that this job opened, started to test or closed.");
            }
            catch
            {
                meter.Dispose();
                throw;
            }
        }
    }

    private static void Try(Action report)
    {
        try { report(); }
        catch (Exception) { }
    }
}

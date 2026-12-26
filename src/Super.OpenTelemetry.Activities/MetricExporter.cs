using System.Diagnostics;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Sends the metrics of each run at its end, before a suspension and, as long as activities end, once per interval. It
/// needs no timer, because a job whose activities do not end has nothing new to report.
/// </summary>
internal sealed class MetricExporter : IDisposable
{
    internal const string SinkName = "OpenTelemetryMetrics";
    private readonly OtlpSettings _settings;
    private readonly Action<string, TraceEventType> _limitLog, _ignoredLog, _log;
    private readonly MetricSink _sink;
    private readonly SinkPipeline _pipeline;
    // A host can share one extension between runs. The lock is for both collections.
    private readonly Dictionary<ExtensionDispatchTrackingParticipant, RunMetrics> _runs = new(ReferenceEqualityComparer.Instance);
    private readonly List<RunMetrics> _finished = [];

    /// <param name="settings">For the metrics signal.</param>
    /// <param name="http">The route to its address.</param>
    /// <param name="budget">Shared with the traces of the same run, so that both flushes have one time limit.</param>
    internal MetricExporter(OtlpSettings settings, OutboundHttp http, object budget)
    {
        _settings = settings;
        _log = SuperExtensions.CaptureLogger("SUPER-D021");
        _limitLog = SuperExtensions.CaptureLogger("SUPER-D046");
        _ignoredLog = SuperExtensions.CaptureLogger(CustomMetrics.DiagnosticCode);
        _sink = new(new OtlpClient(http.CreateClient(), settings), SuperExtensions.CaptureLogger("SUPER-D009"));
        _pipeline = new(_sink, new SinkOptions
        {
            DiagnosticName = SinkName,
            // One item is an export, and a run has one per interval.
            Capacity = 64,
            Reserved = 16,
            BatchSize = 8,
            BatchDelay = TimeSpan.Zero,
            // The client retries by the protocol's rules.
            MaxRetries = 0,
            DrainTimeout = settings.FlushTimeout,
        }) { Budget = budget };
    }

    private RunMetrics For(ExtensionDispatchTrackingParticipant owner)
    {
        lock (_runs)
        {
            if (!_runs.TryGetValue(owner, out var run)) _runs.Add(owner, run = Create());
            return run;
        }
    }

    private RunMetrics Create()
    {
        var run = new RunMetrics(_settings, () => _limitLog($"The metrics of this run have more than {_settings.SeriesLimit} series in one metric, " +
            $"{MetricStore.MaxValues} values of one attribute or {MetricStore.MaxAttributes} attributes. Further ones are combined " +
            "under otel.metric.overflow. Use attributes with fewer different values.", TraceEventType.Warning));
        if (run.Slot.Index == null)
            _log("OpenTelemetry could not reserve an identity for metrics in the local application data of this user. " +
                "This run uses a random service.instance.id for its metrics.", TraceEventType.Warning);
        return run;
    }

    internal void Start(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner) => For(owner).Start(context, owner);

    internal void End(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        var run = For(owner);
        run.End(context, owner);
        Send(run.TryExport(context.Run, owner));
    }

    internal void Fault(ActivityFaultEvent fault, ExtensionDispatchTrackingParticipant owner) => For(owner).Fault(fault, owner);

    /// <summary>False if the run ignores the value.</summary>
    internal bool Record(ExtensionDispatchTrackingParticipant owner, Measurement value)
    {
        if (owner.CurrentRun is not { } context) return false;
        var run = For(owner);
        bool taken = run.Record(value, context, owner);
        if (!taken && owner.Configuration?.Health.FirstMetricWarning(noDestination: false) != false)
            _ignoredLog(CustomMetrics.Explain("Its name already has another instrument or unit in this run, " +
                $"or the run has more than {MetricStore.MaxInstruments} names."), TraceEventType.Warning);
        Send(run.TryExport(context, owner));
        return taken;
    }

    internal void Finish(ExtensionDispatchTrackingParticipant owner, RunContext context, RunEnd end)
    {
        if (owner.FirstEvent == null) return;
        var run = For(owner);
        Send(run.Finish(context, owner, end), last: true);
        lock (_runs)
            if (_runs.Remove(owner)) _finished.Add(run);
    }

    private void Send(MetricExport? export, bool last = false)
    {
        if (export != null && !_pipeline.AdmitDeferred(_sink.Wrap(export), reserved: last)) export.Drop();
    }

    internal void Flush()
    {
        RunMetrics[] finished;
        lock (_runs) finished = _finished.ToArray();
        if (!_pipeline.Flush())
        {
            _sink.Report($"OpenTelemetry flush timed out after {_settings.FlushTimeout.TotalSeconds:0} s. Unsent metrics may be lost.");
            return;
        }
        // Nothing of these runs is on its way anymore. Otherwise the next run could overtake them under the same identity.
        lock (_runs)
            foreach (var run in finished)
                if (_finished.Remove(run)) run.Dispose();
    }

    public void Dispose()
    {
        _pipeline.Dispose();
        // The worker can still be sending when this wait ends. The next run must not get the identity before that.
        if (_pipeline.Completion.IsCompleted) Release();
        else _pipeline.Completion.ContinueWith(_ => Release(), TaskScheduler.Default);
    }

    private void Release()
    {
        lock (_runs)
        {
            foreach (var run in _finished.Concat(_runs.Values)) run.Dispose();
            _finished.Clear();
            _runs.Clear();
        }
    }
}

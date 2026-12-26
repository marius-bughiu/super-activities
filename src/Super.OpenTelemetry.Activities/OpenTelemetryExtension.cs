using System.Activities;
using System.Diagnostics;
using Super.Extensions;
using Super.OpenTelemetry.Activities;
using UiPath.Activities.Api.Base;
using Activity = System.Activities.Activity;

[assembly: SuperExtension(typeof(OpenTelemetryExtension))]

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Sends one trace and the metrics of each workflow run to an OTLP/HTTP collector. The job is the root span and every
/// activity that the project's rules select is a span below it. Metrics count every activity. If the project asks for it,
/// the messages of Log Message activities follow as log records. Add
/// <c>Hierarchy, Faults</c> under Additional events on Super Initialize for exact nesting and exception details.
/// </summary>
public sealed class OpenTelemetryExtension : ISpanSink, IMetricSink, ILogSink, IStaticActivityFilter, ISinkExtension, IProtectedRecordConsumer, IDisposable
{
    internal const string SinkName = "OpenTelemetry", LogSinkName = "OpenTelemetryLogs";
    private readonly OtlpSettings? _settings, _logSettings;
    private readonly RecordSink<SpanRecord>? _sink;
    private readonly RecordSink<WorkflowLog>? _logSink;
    private readonly SinkPipeline? _pipeline, _logs;
    private readonly MetricExporter? _metrics;
    private readonly List<(OutboundHttp Http, Uri Endpoint)> _routes = [];

    /// <summary>Discovery reads the settings of the current run. Without a collector address the sink stays dormant.</summary>
    public OpenTelemetryExtension() : this(SuperExtensions.CurrentSettings) { }

    /// <summary>Create the sink for a host that registers its own extensions. The host disposes it after the last run.</summary>
    public OpenTelemetryExtension(IActivitiesSettingsReader? settings)
    {
        var log = SuperExtensions.CaptureLogger("SUPER-D021");
        // All signals read most settings, and each problem needs one warning.
        var warned = new HashSet<string>(StringComparer.Ordinal);
        void Warn(string message)
        {
            if (warned.Add(message)) log(message, TraceEventType.Warning);
        }
        // Standard variables and disable switches also apply to a host's plain settings.
        var run = settings as RunConfiguration ?? new RunConfiguration(settings);
        string? refused = null;
        var traces = OtlpSettings.Read(run, OtlpSignal.Traces, Warn, message => refused = message);
        var metrics = OtlpSettings.Read(run, OtlpSignal.Metrics, Warn, message => refused = message);
        // Logs are only on if the project asks for them, so a backend without them always needs a word.
        var logs = OtlpSettings.Read(run, OtlpSignal.Logs, Warn);
        // A backend for one signal is a choice. It needs a word only if nothing is left to send.
        if (refused != null && traces == null && metrics == null && logs == null) Warn(refused);
        try
        {
            foreach (var signal in new[] { traces, metrics, logs })
                if (signal != null) _routes.Add((OutboundHttp.Resolve(run).For(signal.Endpoint), signal.Endpoint));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            log("OpenTelemetry is dormant. Check the outbound HTTP settings and credentials.", TraceEventType.Error);
            _routes.Clear();
            return;
        }

        var budget = new object();
        OutboundHttp Route(OtlpSettings signal) => _routes.First(route => ReferenceEquals(route.Endpoint, signal.Endpoint)).Http;
        if (metrics != null) _metrics = new(metrics, Route(metrics), budget);
        if (logs != null)
        {
            _logSettings = logs;
            _logSink = new("log messages", static message => (message.Run, message.Origin), LogEncoder.Write, logs,
                new OtlpClient(Route(logs).CreateClient(), logs), SuperExtensions.CaptureLogger("SUPER-D009"));
            // A long message has about a kilobyte, so a slow collector cannot fill the memory of the job.
            _logs = Queue(_logSink, LogSinkName, 4096, logs);
        }
        if (traces == null) return;
        _settings = traces;
        _sink = new("spans", static span => (span.Run, span.Origin), new SpanEncoder(traces).Write, traces,
            new OtlpClient(Route(traces).CreateClient(), traces), SuperExtensions.CaptureLogger("SUPER-D009"));
        // One release can hold the default tail and every activity that is still open.
        // The rest is room for spans that wait behind a slow request.
        // The job span comes last and every other span leads to it. A host can share this queue between runs.
        _pipeline = Queue(_sink, SinkName, 3 * SpanTree.MaxOpen, traces, reserved: 64);

        SinkPipeline Queue(ISink sink, string name, int capacity, OtlpSettings signal, int reserved = 0) => new(sink, new SinkOptions
        {
            DiagnosticName = name,
            Capacity = capacity,
            Reserved = reserved,
            BatchSize = 512,
            BatchDelay = TimeSpan.FromSeconds(1),
            // The client retries by the protocol's rules. Repeating a whole batch would duplicate records.
            MaxRetries = 0,
            DrainTimeout = signal.FlushTimeout,
        }) { Budget = budget };
    }

    /// <inheritdoc />
    public string Name => SinkName;

    /// <summary>Metrics count every activity. Spans come from the run's shared span tree and need no callbacks.</summary>
    public bool AppliesTo(Activity activity) => _metrics != null;

    /// <summary>Requests capture only when a configured, enabled sink needs arguments.</summary>
    public bool CapturesArguments => _settings?.Arguments == true;

    // Spans bypass the queue's own filter, and an exception's text needs its own switch.
    bool IProtectedRecordConsumer.ProtectRecords => _settings is { Arguments: true } or { Messages: true };

    // Metrics need no hierarchy, but the type of an exception.
    WorkflowEvents IWorkflowEventExtension.Subscriptions => _pipeline != null ? WorkflowEvents.Hierarchy | WorkflowEvents.Faults
        : _metrics != null ? WorkflowEvents.Faults : WorkflowEvents.None;

    void IActivityExtension.OnActivityStarted(ExtensionExecutionContext context)
    {
        if (RuntimeScope.Dispatcher is { } owner) _metrics?.Start(context, owner);
    }

    void IActivityExtension.OnActivityClosed(ExtensionExecutionContext context)
    {
        if (RuntimeScope.Dispatcher is { } owner) _metrics?.End(context, owner);
    }

    void IWorkflowEventExtension.OnActivityFaulted(ActivityFaultEvent context)
    {
        if (RuntimeScope.Dispatcher is { } owner) _metrics?.Fault(context, owner);
    }

    bool ISpanSink.AcceptsSpans => _pipeline != null;

    void ISpanSink.OnSpan(SpanRecord span) => _pipeline?.AdmitDeferred(_sink!.Wrap(span), reserved: span.IsJob);

    void ISpanSink.FlushSpans() => Flush();

    bool IMetricSink.AcceptsMetrics => _metrics != null;

    bool IMetricSink.OnMetric(ExtensionDispatchTrackingParticipant owner, Measurement value) => _metrics?.Record(owner, value) == true;

    void IMetricSink.FinishMetrics(ExtensionDispatchTrackingParticipant owner, RunContext run, RunEnd end) => _metrics?.Finish(owner, run, end);

    void IMetricSink.FlushMetrics() => Flush();

    bool ILogSink.AcceptsLogs => _logs != null;

    LogSeverity ILogSink.MinimumSeverity => _logSettings?.MinimumSeverity ?? LogSeverity.Fatal;

    void ILogSink.OnLog(WorkflowLog message) => _logs?.AdmitDeferred(_logSink!.Wrap(message));

    void ILogSink.FlushLogs() => Flush();

    // A run asks for one flush of each extension, so this covers all signals. They share one time limit.
    private void Flush()
    {
        if (_pipeline?.Flush() == false) _sink!.ReportTimeout();
        if (_logs?.Flush() == false) _logSink!.ReportTimeout();
        _metrics?.Flush();
    }

    string? ISinkExtension.SinkName => _routes.Count == 0 ? null : SinkName;

    void ISinkExtension.RegisterConnectivity(IActivitiesSettingsReader settings)
    {
        // The signals usually go to one server.
        foreach (var (http, endpoint) in _routes.DistinctBy(static route => route.Endpoint.GetLeftPart(UriPartial.Authority)))
            http.RegisterSink(settings, SinkName, endpoint);
    }

    /// <summary>Stop the sink. A preceding flush of the same records shares its time limit.</summary>
    public void Dispose()
    {
        _pipeline?.Dispose();
        _logs?.Dispose();
        _metrics?.Dispose();
    }
}

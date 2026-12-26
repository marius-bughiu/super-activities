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
/// activity that the project's rules select is a span below it. Metrics count every activity. Add
/// <c>Hierarchy, Faults</c> under Additional events on Super Initialize for exact nesting and exception details.
/// </summary>
public sealed class OpenTelemetryExtension : ISpanSink, IMetricSink, IStaticActivityFilter, ISinkExtension, IProtectedRecordConsumer, IDisposable
{
    internal const string SinkName = "OpenTelemetry";
    private readonly OtlpSettings? _settings;
    private readonly SpanSink? _sink;
    private readonly SinkPipeline? _pipeline;
    private readonly MetricExporter? _metrics;
    private readonly List<(OutboundHttp Http, Uri Endpoint)> _routes = [];

    /// <summary>Discovery reads the settings of the current run. Without a collector address the sink stays dormant.</summary>
    public OpenTelemetryExtension() : this(SuperExtensions.CurrentSettings) { }

    /// <summary>Create the sink for a host that registers its own extensions. The host disposes it after the last run.</summary>
    public OpenTelemetryExtension(IActivitiesSettingsReader? settings)
    {
        var log = SuperExtensions.CaptureLogger("SUPER-D021");
        // Both signals read most settings, and each problem needs one warning.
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
        // A backend for one signal is a choice. It needs a word only if nothing is left to send.
        if (refused != null && traces == null && metrics == null) Warn(refused);
        try
        {
            if (traces != null) _routes.Add((OutboundHttp.Resolve(run).For(traces.Endpoint), traces.Endpoint));
            if (metrics != null) _routes.Add((OutboundHttp.Resolve(run).For(metrics.Endpoint), metrics.Endpoint));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            log("OpenTelemetry is dormant. Check the outbound HTTP settings and credentials.", TraceEventType.Error);
            _routes.Clear();
            return;
        }

        var budget = new object();
        if (metrics != null) _metrics = new(metrics, _routes[^1].Http, budget);
        if (traces == null) return;
        _settings = traces;
        _sink = new SpanSink(traces, new OtlpClient(_routes[0].Http.CreateClient(), traces), SuperExtensions.CaptureLogger("SUPER-D009"));
        _pipeline = new SinkPipeline(_sink, new SinkOptions
        {
            DiagnosticName = SinkName,
            // One release can hold the default tail and every activity that is still open.
            // The rest is room for spans that wait behind a slow request.
            Capacity = 3 * SpanTree.MaxOpen,
            // The job span comes last and every other span leads to it. A host can share this queue between runs.
            Reserved = 64,
            BatchSize = 512,
            BatchDelay = TimeSpan.FromSeconds(1),
            // The client retries by the protocol's rules. Repeating a whole batch would duplicate spans.
            MaxRetries = 0,
            DrainTimeout = traces.FlushTimeout,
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

    // A run asks for one flush of each extension, so this covers both signals. They share one time limit.
    private void Flush()
    {
        if (_pipeline?.Flush() == false)
            _sink!.Report($"OpenTelemetry flush timed out after {_settings!.FlushTimeout.TotalSeconds:0} s. Unsent spans may be lost.");
        _metrics?.Flush();
    }

    string? ISinkExtension.SinkName => _routes.Count == 0 ? null : SinkName;

    void ISinkExtension.RegisterConnectivity(IActivitiesSettingsReader settings)
    {
        // Both signals usually go to one server.
        foreach (var (http, endpoint) in _routes.DistinctBy(static route => route.Endpoint.GetLeftPart(UriPartial.Authority)))
            http.RegisterSink(settings, SinkName, endpoint);
    }

    /// <summary>Stop the sink. A preceding flush of the same spans and metrics shares its time limit.</summary>
    public void Dispose()
    {
        _pipeline?.Dispose();
        _metrics?.Dispose();
    }
}

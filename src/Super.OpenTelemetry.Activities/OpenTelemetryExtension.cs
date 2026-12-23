using System.Activities;
using System.Diagnostics;
using Super.Extensions;
using Super.OpenTelemetry.Activities;
using UiPath.Activities.Api.Base;
using Activity = System.Activities.Activity;

[assembly: SuperExtension(typeof(OpenTelemetryExtension))]

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Sends one trace per workflow run to an OTLP/HTTP collector. The job is the root span and every
/// activity that the project's rules select is a span below it. Add <c>Hierarchy, Faults</c> under
/// Additional events on Super Initialize for exact nesting and exception details.
/// </summary>
public sealed class OpenTelemetryExtension : ISpanSink, IStaticActivityFilter, ISinkExtension, IProtectedRecordConsumer, IDisposable
{
    internal const string SinkName = "OpenTelemetry";
    private readonly OtlpSettings? _settings;
    private readonly OutboundHttp? _http;
    private readonly SpanSink? _sink;
    private readonly SinkPipeline? _pipeline;

    /// <summary>Discovery reads the settings of the current run. Without a collector address the sink stays dormant.</summary>
    public OpenTelemetryExtension() : this(SuperExtensions.CurrentSettings) { }

    /// <summary>Create the sink for a host that registers its own extensions. The host disposes it after the last run.</summary>
    public OpenTelemetryExtension(IActivitiesSettingsReader? settings)
    {
        var log = SuperExtensions.CaptureLogger("SUPER-D021");
        // Standard variables and disable switches also apply to a host's plain settings.
        var run = settings as RunConfiguration ?? new RunConfiguration(settings);
        var read = OtlpSettings.Read(run, message => log(message, TraceEventType.Warning));
        if (read == null) return;
        try { _http = OutboundHttp.Resolve(run).For(read.Endpoint); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            log("OpenTelemetry is dormant. Check the outbound HTTP settings and credentials.", TraceEventType.Error);
            return;
        }

        _settings = read;
        _sink = new SpanSink(read, new OtlpClient(_http.CreateClient(), read), SuperExtensions.CaptureLogger("SUPER-D009"));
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
            DrainTimeout = read.FlushTimeout,
        });
    }

    /// <inheritdoc />
    public string Name => SinkName;

    /// <summary>Spans come from the run's shared span tree. Activity callbacks are not needed.</summary>
    public bool AppliesTo(Activity activity) => false;

    /// <summary>Requests capture only when a configured, enabled sink needs arguments.</summary>
    public bool CapturesArguments => _settings?.Arguments == true;

    // Spans bypass the queue's own filter, and an exception's text needs its own switch.
    bool IProtectedRecordConsumer.ProtectRecords => _settings is { Arguments: true } or { Messages: true };

    bool ISpanSink.AcceptsSpans => _pipeline != null;

    void ISpanSink.OnSpan(SpanRecord span) => _pipeline?.AdmitDeferred(_sink!.Wrap(span), reserved: span.IsJob);

    void ISpanSink.FlushSpans()
    {
        if (_pipeline?.Flush() == false)
            _sink!.Report($"OpenTelemetry flush timed out after {_settings!.FlushTimeout.TotalSeconds:0} s. Unsent spans may be lost.");
    }

    string? ISinkExtension.SinkName => _pipeline == null ? null : SinkName;

    void ISinkExtension.RegisterConnectivity(IActivitiesSettingsReader settings) =>
        _http?.RegisterSink(settings, SinkName, _settings!.Endpoint);

    /// <summary>Stop the sink. A preceding flush of the same spans shares its time limit.</summary>
    public void Dispose() => _pipeline?.Dispose();
}

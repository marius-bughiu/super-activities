using ActivityContext = System.Activities.ActivityContext;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.AppInsights.Activities;

/// <summary>Sends the spans and events of a run through one ordered sink pipeline.</summary>
internal sealed class TelemetryDelivery : IDisposable
{
    internal const string SinkName = "AppInsights";

    // A cached sender may be used by several runs. Keep only the detached HTTP
    // profile and destination. The sending workflow owns its probe registration.
    internal sealed record Destination(OutboundHttp Http, Uri Endpoint)
    {
        internal void Register(IActivitiesSettingsReader? settings) => Http.RegisterSink(settings, SinkName, Endpoint);
    }

    internal Destination? Ingestion { get; init; }

    private const string QueueRejection =
        "could not queue an event. Check for a full queue, shutdown or rejection by the redaction policy.";

    // Azure's batch processor can remain rooted independently of the extension. Keep its
    // shutdown registration alive until the owned sender finishes its final send and disposal.
    private static readonly ConditionalWeakTable<object, TelemetryDelivery> Live = new();
    private readonly object _registration;
    private readonly Action<string, TraceEventType> _log;
    private readonly IDisposable? _owned;
    private readonly IAppInsightsEventSink _client;
    private readonly AzureMonitorEventSink? _azure;
    private readonly AppInsightsSettings _settings;
    private readonly SinkPipeline _pipeline;
    private readonly ConditionalWeakTable<SinkEvent, Receipt>? _receipts;
    // Queue items carry text only. What belongs to one stays reachable for as long as it is in the queue.
    private readonly ConditionalWeakTable<SinkEvent, SpanRecord> _spans = new();
    private readonly ConditionalWeakTable<SinkEvent, TelemetryOrigin> _origins = new();
    private readonly int _seconds;
    private int _recordFailureReported, _admissionFailureReported;
    private long _timeoutThrough, _submitted;

    internal TelemetryDelivery(AppInsightsSettings settings, IAppInsightsEventSink sink, bool ownsSink = false,
        bool shared = false)
    {
        // A shared sender must never retain the first job's logger or send its warnings to another job.
        _log = shared ? static (_, _) => { } : SuperExtensions.CaptureLogger("SUPER-D009");
        if (shared) _receipts = new();
        _client = sink;
        _azure = sink as AzureMonitorEventSink;
        _settings = settings;
        SendsSpans = _azure != null && !shared && SpanActivity.Supported;
        _seconds = settings.FlushTimeoutSeconds;
        _owned = ownsSink ? (IDisposable)sink : null;
        _registration = ownsSink ? ((AzureMonitorEventSink)sink).Lifetime : new object();
        Live.Add(_registration, this);
        _pipeline = new SinkPipeline(new Adapter(this), new SinkOptions
        {
            // A standalone sender sees only explicit calls. A run can release the
            // entire default tail at once, even while the worker is in an SDK call.
            DiagnosticName = SinkName,
            // With spans, the rest is room for activities that were still open and for items behind a slow request.
            Capacity = shared ? 512 : SendsSpans ? 3 * SpanTree.MaxOpen : new SinkOptions().Capacity,
            // The request comes last and every dependency leads to it.
            Reserved = SendsSpans ? 64 : 0,
            BatchSize = SendsSpans ? 512 : 64,
            DrainTimeout = TimeSpan.FromSeconds(_seconds),
            ReportShutdownTimeout = !shared,
            // The SDK handles retries and optional offline replay. Replaying a whole batch
            // after partial acceptance would duplicate the events the endpoint accepted.
            MaxRetries = 0,
        });
    }

    /// <summary>False for a caller's own sink, which receives named events only.</summary>
    internal bool SendsSpans { get; }

    internal long DroppedCount => _pipeline.DroppedCount;
    internal Task Completion => _pipeline.Completion;

    private SinkEvent Snapshot(string name, IReadOnlyDictionary<string, string>? properties, DateTime? eventTime) =>
        new(name, properties, eventTime ?? (_azure != null ? DateTime.UtcNow : null));

    internal void TrackActivity(string name, IReadOnlyDictionary<string, string> properties, DateTime eventTime) =>
        CheckSubmission(_pipeline.Submit(Snapshot(name, properties, eventTime), Attribute(null)));

    internal void TrackSpan(SpanRecord span)
    {
        var item = new SinkEvent("span");
        _spans.Add(item, span);
        _pipeline.AdmitDeferred(item, reserved: span.IsJob);
    }

    // Several runs can submit the same record to one sink. Each needs an instance of its own for its origin.
    internal bool TrackRecord(SinkEvent record) =>
        CheckSubmission(_pipeline.SubmitExplicit(new(record.Name, record.Properties, record.EventTime), null, Attribute(null)));

    // The rules of the event also apply to its role if it belongs to no known run.
    internal void TrackExplicit(string name, IReadOnlyDictionary<string, string>? properties, ValueRedaction redaction) =>
        CheckSubmission(_pipeline.SubmitExplicit(Snapshot(name, properties, null), null, Attribute(null, redaction)));

    internal void TrackExplicit(string name, IReadOnlyDictionary<string, string>? properties, ActivityContext context) =>
        CheckSubmission(_pipeline.SubmitExplicit(Snapshot(name, properties, null), context, Attribute(context)));

    // The mandatory queue filter can replace an event, so remember the origin of the final instance.
    private Action<SinkEvent>? Attribute(ActivityContext? context, ValueRedaction? redaction = null)
    {
        if (_azure == null) return null;
        var origin = TelemetryOrigin.Current(context) ??
            (redaction == null ? null : new TelemetryOrigin(CloudRole.Of(_azure.Role, redaction)));
        return origin == null ? null : item => _origins.AddOrUpdate(item, origin);
    }

    private bool CheckSubmission(bool submitted)
    {
        if (!submitted && !_pipeline.IsClosing &&
            Interlocked.Exchange(ref _admissionFailureReported, 1) == 0)
            Warn(QueueRejection);
        return submitted;
    }

    internal void Flush()
    {
        var target = _pipeline.AcceptedCount;
        if (!_pipeline.Flush() && Interlocked.Exchange(ref _timeoutThrough, target) != target)
            Warn(TimeoutMessage);
    }

    private string TimeoutMessage => $"flush timed out after {_seconds} s. Unsent telemetry may be lost.";

    // Only explicit standalone activities wait here. A result belongs to one event. Later jobs
    // can join a queued batch after an earlier caller's deadline without inheriting its timeout.
    private sealed class Receipt
    {
        public string? Warning;
    }

    internal string? TrackAndFlush(string name, IReadOnlyDictionary<string, string> properties, ActivityContext? context = null,
        TelemetryOrigin? origin = null)
    {
        var item = Snapshot(name, properties, null);
        var receipt = new Receipt();
        // The worker must find the receipt on the final event, even when it starts before this call returns.
        return _pipeline.EnqueueAndFlush(item, prepared =>
        {
            _receipts!.Add(prepared, receipt);
            if (origin != null) _origins.AddOrUpdate(prepared, origin);
        }, context) switch
        {
            SinkDrainResult.Rejected => QueueRejection,
            SinkDrainResult.TimedOut => TimeoutMessage,
            _ => receipt.Warning,
        };
    }

    private void Warn(string message) => _log("App Insights " + message, TraceEventType.Warning);

    public void Dispose() => _pipeline.Dispose();

    private sealed class Adapter(TelemetryDelivery owner) : ISink, IDisposable
    {
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            // Both submission and ForceFlush can block. Submit the next batch only after the
            // previous HTTP result is known so every standalone caller sees its own rejection.
            owner._submitted += batch.Count;
            bool failed = false;
            for (int i = 0; i < batch.Count; i++)
            {
                var item = batch[i];
                int shortened = 0;
                try
                {
                    if (owner._spans.TryGetValue(item, out var span))
                    {
                        var origin = new TelemetryOrigin(CloudRole.Of(span.Run), new(span.TraceId, span.SpanId, span.Run.Trace.Flags, null), span.Run.ProcessName);
                        owner._azure!.TrackSpan(SpanActivity.Convert(span, owner._settings, origin.Role, out shortened), origin.Role);
                        foreach (var (name, time, properties) in SpanActivity.Events(span)) shortened += owner._azure.TrackEvent(name, properties, time, origin);
                    }
                    else if (owner._azure != null)
                        shortened = owner._azure.TrackEvent(item.Name, item.Properties, item.EventTime, owner._origins.TryGetValue(item, out var known) ? known : null);
                    else if (item.EventTime is { } time) owner._client.TrackEvent(item.Name, item.Properties, time);
                    else owner._client.TrackEvent(item.Name, item.Properties);
                    if (shortened > 0) owner._pipeline.CountTruncated(i, shortened);
                }
                catch (Exception)
                {
                    failed = true;
                    const string message = "could not record an event. Some telemetry may be lost.";
                    if (owner._receipts != null) SetWarning(item, message);
                    else if (Interlocked.Exchange(ref owner._recordFailureReported, 1) == 0) owner.Warn(message);
                }
            }

            string? warning = null;
            try { owner._client.Flush(); }
            catch (IngestionException ex) { warning = $"ingestion returned HTTP {ex.Status}. Some telemetry may be lost."; }
            catch (Exception) { warning = "could not send telemetry."; }
            if (warning != null)
            {
                if (owner._receipts != null)
                {
                    foreach (var item in batch) SetWarning(item, warning);
                }
                else if (owner._submitted > Interlocked.Read(ref owner._timeoutThrough) &&
                    !cancellationToken.IsCancellationRequested)
                {
                    owner.Warn(warning);
                }
            }
            return failed || warning != null
                ? ValueTask.FromException(new InvalidOperationException("The batch was not fully delivered."))
                : ValueTask.CompletedTask;
        }

        private void SetWarning(SinkEvent item, string message)
        {
            if (owner._receipts!.TryGetValue(item, out var receipt)) receipt.Warning ??= message;
        }

        public void Dispose()
        {
            try { owner._owned?.Dispose(); }
            finally { Live.Remove(owner._registration); }
        }
    }
}

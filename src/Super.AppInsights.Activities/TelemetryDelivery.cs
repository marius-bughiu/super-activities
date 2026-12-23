using ActivityContext = System.Activities.ActivityContext;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.AppInsights.Activities;

/// <summary>Adapts the existing Application Insights client to one ordered sink pipeline.</summary>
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
    private readonly SinkPipeline _pipeline;
    private readonly ConditionalWeakTable<SinkEvent, Receipt>? _receipts;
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
        _seconds = settings.FlushTimeoutSeconds;
        _owned = ownsSink ? (IDisposable)sink : null;
        _registration = ownsSink ? ((AzureMonitorEventSink)sink).Lifetime : new object();
        Live.Add(_registration, this);
        _pipeline = new SinkPipeline(new Adapter(this), new SinkOptions
        {
            // A standalone sender sees only explicit calls. A run can release the
            // entire default tail at once, even while the worker is in an SDK call.
            DiagnosticName = SinkName,
            Capacity = shared ? 512 : new SinkOptions().Capacity,
            BatchSize = 64,
            DrainTimeout = TimeSpan.FromSeconds(_seconds),
            ReportShutdownTimeout = !shared,
            // The SDK handles retries and optional offline replay. Replaying a whole batch
            // after partial acceptance would duplicate the events the endpoint accepted.
            MaxRetries = 0,
        });
    }

    internal long DroppedCount => _pipeline.DroppedCount;
    internal Task Completion => _pipeline.Completion;

    private SinkEvent Snapshot(string name, IReadOnlyDictionary<string, string>? properties, DateTime? eventTime) =>
        new(name, properties, eventTime ?? (_client is AzureMonitorEventSink ? DateTime.UtcNow : null));

    internal void TrackActivity(string name, IReadOnlyDictionary<string, string> properties, DateTime eventTime) =>
        CheckSubmission(_pipeline.TryEnqueue(Snapshot(name, properties, eventTime)));

    internal bool TrackRecord(SinkEvent record) =>
        CheckSubmission(_pipeline.TryEnqueueExplicit(record));

    internal void TrackExplicit(string name, IReadOnlyDictionary<string, string>? properties, ActivityContext? context = null) =>
        CheckSubmission(_pipeline.TryEnqueueExplicit(Snapshot(name, properties, null), context));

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

    internal string? TrackAndFlush(string name, IReadOnlyDictionary<string, string> properties, ActivityContext? context = null)
    {
        var item = Snapshot(name, properties, null);
        var receipt = new Receipt();
        // The mandatory queue filter can replace a snapshot. The worker must find
        // the receipt on the final event, even when it starts before this call returns.
        return _pipeline.EnqueueAndFlush(item, prepared => _receipts!.Add(prepared, receipt), context) switch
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
            foreach (var item in batch)
            {
                try
                {
                    if (item.EventTime is { } time) owner._client.TrackEvent(item.Name, item.Properties, time);
                    else owner._client.TrackEvent(item.Name, item.Properties);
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

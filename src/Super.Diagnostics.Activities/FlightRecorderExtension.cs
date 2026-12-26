using System.Activities;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Super.Diagnostics.Activities;
using Super.Extensions;

[assembly: SuperExtension(typeof(FlightRecorderExtension))]

namespace Super.Diagnostics.Activities;

/// <summary>Retains bounded, run-local history for fault reporting and explicit workflow reads.</summary>
public sealed partial class FlightRecorderExtension : IWorkflowEventExtension, IStaticActivityFilter,
    IBindingCleanup, IFaultEvidenceConsumer
{
    // One host-supplied extension may serve concurrent jobs. A retry or reload
    // with a new run context must never expose an earlier policy's snapshots.
    private readonly ConditionalWeakTable<RunContext, Recording> _runs = new();
    private readonly RecorderSettings _settings;
    private readonly Action<string>? _completed;

    /// <summary>Read activation settings for this binding. The recorder defaults to disabled.</summary>
    public FlightRecorderExtension() : this(RecorderSettings.Read(SuperExtensions.CurrentSettings)) { }

    internal FlightRecorderExtension(RecorderSettings settings, Action<string>? completed = null)
    {
        _settings = settings;
        _completed = completed;
    }

    /// <summary>
    /// Create a bounded, in-memory test recorder. The callback receives the JSON on completion,
    /// including successful runs. Check complete before making assertions about an entire execution.
    /// No Robot log, sink or file target is enabled. The callback must return promptly.
    /// </summary>
    public static FlightRecorderExtension CreateTestProfile(Action<string> onCompleted, int maxTransitions = RecorderSettings.TestCount,
        int maxBytes = RecorderSettings.TestBytes, bool captureArguments = false) =>
        new(RecorderSettings.Test(onCompleted, maxTransitions, maxBytes, captureArguments), onCompleted);

    /// <inheritdoc />
    public string Name => "FlightRecorder";

    /// <inheritdoc />
    public bool CapturesArguments => _settings.Enabled && _settings.Arguments;

    FaultDetailOptions? IFaultEvidenceConsumer.FaultDetails => _settings.Failures?.Details;

    /// <inheritdoc />
    public WorkflowEvents Subscriptions => _settings.Enabled
        ? WorkflowEvents.Faults | WorkflowEvents.Lifecycle : WorkflowEvents.None;

    /// <inheritdoc />
    public bool AppliesTo(Activity activity) =>
        // A test can ask whether one of the recorder's own activities ran.
        _settings.Enabled && (_settings.WholeRun || activity is not (GetFlightRecorder or FlushFlightRecorder or SaveFailureSnapshot
            or GetRunSummary));

    /// <inheritdoc />
    public void OnActivityStarted(ExtensionExecutionContext context) => Observe(context);

    /// <inheritdoc />
    public void OnActivityClosed(ExtensionExecutionContext context) => Observe(context);

    private Recording For(RunContext run) => _runs.GetValue(run, _ => new Recording(_settings));

    internal bool HasRecording(RunContext run) => _runs.TryGetValue(run, out _);

    void IBindingCleanup.Release(RunContext binding)
    {
        if (!_runs.TryGetValue(binding, out var recording)) return;
        recording.Release();
        _runs.Remove(binding);
    }

    private void Observe(ExtensionExecutionContext context)
    {
        if (_settings.Enabled) For(context.Run).Observe(context);
    }

    /// <inheritdoc />
    public void OnActivityFaulted(ActivityFaultEvent context)
    {
        if (!_settings.Enabled || context.Handled) return;
        var snapshot = For(context.Run).Failure(context.Run, context);
        if (snapshot != null && _completed == null && RuntimeScope.Dispatcher is { } owner)
            PublishFault(owner, context.Run, snapshot, context.DecisionTime, "unhandled");
    }

    /// <inheritdoc />
    public void OnRunCompleted(RunCompletedEvent context)
    {
        if (!_settings.Enabled) return;
        var recording = For(context.Run);
        try
        {
            if (_completed != null)
                _completed(recording.Snapshot(context.Run, "test").Json);
            else if (context.Outcome == RunOutcome.Faulted && RuntimeScope.Dispatcher is { } owner &&
                     recording.Failure(context.Run, null) is { } snapshot)
                PublishFault(owner, context.Run, snapshot, context.EventTime, "faulted");
        }
        finally { recording.Release(); }
    }

    /// <summary>Read this workflow's snapshot without flushing or clearing it. Returns null when inactive.</summary>
    public static FlightSnapshot? GetSnapshot(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var owner = SuperExtensions.TryDispatcherFor(context);
        if (Active(owner) is not { } recorder) return null;
        using var scope = new RuntimeScope(owner!.Configuration?.Runtime, owner.Configuration, dispatcher: owner);
        var run = owner.ContextFor(context.WorkflowInstanceId);
        return recorder.For(run).Snapshot(run, "read");
    }

    internal static bool Flush(ActivityContext context)
    {
        var owner = SuperExtensions.TryDispatcherFor(context);
        if (Active(owner) is not { } recorder) return false;
        var run = owner!.ContextFor(context.WorkflowInstanceId);
        using var scope = new RuntimeScope(owner.Configuration?.Runtime, owner.Configuration, dispatcher: owner);
        return recorder.Publish(owner, run, recorder.For(run).Snapshot(run, "manual"), DateTime.UtcNow);
    }

    private static FlightRecorderExtension? Active(ExtensionDispatchTrackingParticipant? owner)
    {
        if (owner == null || owner.Configuration?.IsDisabled(typeof(FlightRecorderExtension)) == true) return null;
        return owner.Extensions.OfType<FlightRecorderExtension>()
            .FirstOrDefault(e => e._settings.Enabled && !owner.Failures.IsDisabled(e));
    }

    private bool Publish(ExtensionDispatchTrackingParticipant owner, RunContext run, FlightSnapshot snapshot, DateTime time)
    {
        bool written = false;
        if (_settings.Targets.HasFlag(FlightTarget.RobotLog))
            written |= Try(() => DiagnosticLog.TrySummary(owner.Configuration?.Runtime, Summary(snapshot)));
        if (_settings.Targets.HasFlag(FlightTarget.File))
            written |= Try(() =>
            {
                FlightFiles.Write(_settings.Directory!, Encoding.UTF8.GetBytes(snapshot.Json),
                    _settings.Files, _settings.Days, DateTime.UtcNow);
                return true;
            });
        if (_settings.Targets.HasFlag(FlightTarget.Sinks))
            written |= Try(() =>
            {
                var fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Record"] = owner.Policy.Redaction.PrepareRecord(snapshot.Json),
                    [TelemetryConventions.WorkflowInstanceId] = run.WorkflowInstanceId.ToString("D"),
                    [TelemetryConventions.TraceId] = run.TraceId
                };
                if (run.JobId is { } job) fields[TelemetryConventions.JobKey] = job.ToString("D");
                return owner.TryPublishRecord(new SinkEvent(Recording.Kind, fields, time));
            });
        return written;
    }

    private static bool Try(Func<bool> publish)
    {
        try { return publish(); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "A flight recorder target failed. Check its settings and permissions.");
            return false;
        }
    }

    // One bounded Robot entry, without arguments or a local path. Keep a suffix
    // so the original fault is always visible even when the history is long.
    internal static string Summary(FlightSnapshot snapshot)
    {
        using var json = JsonDocument.Parse(snapshot.Json);
        var root = json.RootElement;
        var steps = root.GetProperty("transitions");
        var header = $"Flight recorder {root.GetProperty("reason").GetString()} " +
            $"workflow={root.GetProperty("workflowInstanceId").GetString()} count={snapshot.Count} dropped={snapshot.Dropped}";
        int left = 4000 - Encoding.UTF8.GetByteCount(header);
        var items = new Stack<string>();
        for (int i = steps.GetArrayLength() - 1; i >= 0; i--)
        {
            var step = steps[i];
            string text = " | " + step.GetProperty("state").GetString() + " " + step.GetProperty("displayName").GetRawText();
            left -= Encoding.UTF8.GetByteCount(text);
            if (left < 0) break;
            items.Push(text);
        }
        return header + string.Concat(items);
    }
}

using System.Activities;
using Super.Diagnostics.Activities;
using Super.Extensions;

[assembly: SuperExtension(typeof(RunSummaryExtension))]

namespace Super.Diagnostics.Activities;

/// <summary>
/// Counts what a run did and sends one <c>job.summary</c> record at its end. Volume and level settings do not
/// change the counts. Get Run Summary reads them earlier.
/// </summary>
public sealed class RunSummaryExtension : IRunSummarySource, IStaticActivityFilter
{
    internal const string Kind = TelemetrySchema.Prefix + "job.summary";
    private readonly SummarySettings _settings;

    /// <summary>Read the settings of this binding. The summary is on by default.</summary>
    public RunSummaryExtension() : this(SummarySettings.Read(SuperExtensions.CurrentSettings)) { }

    internal RunSummaryExtension(SummarySettings settings) => _settings = settings;

    /// <inheritdoc />
    public string Name => "RunSummary";

    /// <summary>The summary never contains argument values.</summary>
    public bool CapturesArguments => false;

    /// <summary>Exception types need fault records. Without them the summary has the other counts only.</summary>
    public WorkflowEvents Subscriptions => _settings.Enabled ? WorkflowEvents.Faults : WorkflowEvents.None;

    /// <inheritdoc />
    public bool AppliesTo(Activity activity) => _settings.Enabled;

    /// <inheritdoc />
    public void OnActivityStarted(ExtensionExecutionContext context)
    {
        if (RuntimeScope.Dispatcher is { } owner && _settings.Enabled) For(owner).Start(context, owner);
    }

    /// <inheritdoc />
    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        if (RuntimeScope.Dispatcher is { } owner && _settings.Enabled) For(owner).End(context, owner);
    }

    /// <inheritdoc />
    public void OnActivityFaulted(ActivityFaultEvent context)
    {
        if (RuntimeScope.Dispatcher is { } owner && _settings.Enabled) For(owner).Fault(context, owner);
    }

    private RunTotals For(ExtensionDispatchTrackingParticipant owner) =>
        Volatile.Read(ref owner.SummaryState) as RunTotals ?? Create(owner);

    // The steps of a coded run can start in parallel.
    private RunTotals Create(ExtensionDispatchTrackingParticipant owner)
    {
        var created = new RunTotals(_settings);
        return Interlocked.CompareExchange(ref owner.SummaryState, created, null) as RunTotals ?? created;
    }

    bool IRunSummarySource.Summarizes => _settings.Enabled;

    RunSummaryRecord? IRunSummarySource.Summarize(ExtensionDispatchTrackingParticipant owner, RunEnd end)
    {
        // Nothing ran, for example if the host released an instance that it never started.
        if (owner.FirstEvent == null || owner.CurrentRun is not { } run) return null;
        var status = owner.Configuration?.Health.Snapshot(owner.Configuration) ?? new();
        var report = For(owner).Report(run, owner, status, end);
        string json = owner.Policy.Redaction.PrepareRecord(report.ToJson());
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Record"] = json,
            [TelemetryConventions.WorkflowInstanceId] = run.WorkflowInstanceId.ToString("D"),
            [TelemetryConventions.TraceId] = run.TraceId
        };
        if (run.JobId is { } job) fields[TelemetryConventions.JobKey] = job.ToString("D");
        return new(new SinkEvent(Kind, fields, owner.LastEvent), report.ToAttributes(json));
    }

    /// <summary>The counts up to now. Without an active summary they are zero and marked as unavailable.</summary>
    internal static SummaryReport Read(ActivityContext context)
    {
        var status = SuperExtensions.StatusForRun(context);
        var owner = SuperExtensions.TryDispatcherFor(context);
        if (owner == null || owner.Configuration?.IsDisabled(typeof(RunSummaryExtension)) == true ||
            owner.Extensions.OfType<RunSummaryExtension>().FirstOrDefault(e =>
                e._settings.Enabled && !owner.Failures.IsDisabled(e)) is not { } summary)
            return new() { Status = status, WorkflowInstanceId = context.WorkflowInstanceId };
        return summary.For(owner).Report(owner.ContextFor(context.WorkflowInstanceId), owner, status, end: null);
    }
}

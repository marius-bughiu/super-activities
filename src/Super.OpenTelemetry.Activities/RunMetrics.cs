using System.Activities.Tracking;
using System.Runtime.CompilerServices;
using Super.Extensions;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// The metrics of one run. It counts every activity, whatever the volume policy selects. It keeps numbers and the
/// attributes of a limited number of series, and never an activity, an argument or an exception.
/// </summary>
internal sealed class RunMetrics : IDisposable
{
    private const string Other = "_OTHER";
    private static readonly Instrument
        ActivityDuration = new(Names.MetricActivityDuration, MetricKind.Histogram, "s", "Duration of activities.", Instrument.Steps),
        ActivityFaults = new(Names.MetricActivityFaults, MetricKind.Counter, "{fault}", "Exceptions that activities raised.", []),
        JobDuration = new(Names.MetricJobDuration, MetricKind.Histogram, "s", "Duration of jobs.", Instrument.Runs),
        TransactionDuration = new(Names.MetricTransactionDuration, MetricKind.Histogram, "s", "Duration of queue transactions.", Instrument.Runs),
        TransactionsCompleted = new(Names.MetricTransactionsCompleted, MetricKind.Counter, "{transaction}", "Queue transactions that got a status.", []),
        RetryAttempts = new(Names.MetricRetryAttempts, MetricKind.Counter, "{attempt}", "Attempts of retry scopes.", []);

    private readonly object _gate = new();
    private readonly OtlpSettings _settings;
    private readonly MetricStore _store;
    private readonly StepTracker _steps = new();
    // The queue items that this process took, for as long as a workflow keeps them. An item can get its status in another
    // workflow instance of the job.
    private static readonly ConditionalWeakTable<object, StrongBox<DateTime>> Taken = new();
    private RunContext? _run;
    private (Guid Job, object Owner)? _joined;
    private bool _nested;
    private int _secrets;
    private long _exported = Environment.TickCount64;

    internal MetricSlot Slot { get; } = MetricSlot.Acquire();

    /// <param name="settings">For the metrics signal.</param>
    /// <param name="limited">Called once if a limit applies.</param>
    internal RunMetrics(OtlpSettings settings, Action limited)
    {
        _settings = settings;
        _store = new(settings.Cumulative, settings.SeriesLimit, Slot.Start) { Limited = limited };
    }

    internal void Start(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Join(context.Run, owner);
            Attempt(_steps.Start(context, owner, out var step), context, step);
        }
    }

    internal void End(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Protect(context.Run, owner);
            Attempt(_steps.End(context, owner, out var step), context, step);
            if (context.NeverRan) return;
            if (context.State == ActivityStates.Closed) Transaction(context, owner, step);
            if (step.Visible && context.Settings.Level != ActivityTelemetryLevel.Off && context.Duration is { } duration)
                _store.Add(ActivityDuration, duration.TotalSeconds, WithFile(context.Run,
                    new(Names.ActivityType, ActivityIdentity.ShortName(context.TypeName)), new(Names.ActivityState, context.State)));
        }
    }

    private void Attempt(RetryAttempt attempt, ExtensionExecutionContext context, StepProfile step)
    {
        if (attempt != RetryAttempt.None && context.Settings.Level != ActivityTelemetryLevel.Off)
            _store.Add(RetryAttempts, 1, [new(Names.ActivityType, step.RetriedBy!.GetType().Name), new(Names.RetryRepeated, attempt == RetryAttempt.Repeated)]);
    }

    // Reads the queue item that both activities pass on. Its other content is never touched.
    private void Transaction(ExtensionExecutionContext context, ExtensionDispatchTrackingParticipant owner, StepProfile step)
    {
        if (!step.TakesTransaction && step.Transaction == TransactionResult.None) return;
        var item = owner.PeekArgument(context, "TransactionItem");
        if (step.TakesTransaction)
        {
            // The queue can be empty.
            if (item != null) Taken.AddOrUpdate(item, new(context.EventTime));
            return;
        }
        if (context.Settings.Level == ActivityTelemetryLevel.Off) return;

        var attributes = new List<KeyValuePair<string, object>>
        {
            new(Names.TransactionStatus, step.Transaction switch
            {
                TransactionResult.Successful => "Successful",
                TransactionResult.Unknown => "Unknown",
                _ => "Failed",
            })
        };
        if (step.Transaction is TransactionResult.FailedBusiness or TransactionResult.FailedApplication)
            attributes.Add(new(Names.TransactionExceptionType, step.Transaction == TransactionResult.FailedBusiness ? "Business" : "Application"));
        string? queue = item == null || owner.HidesText(context.Definition) ? null : StepProfile.Value(item, "QueueName") as string;
        string[] changed = [];
        if (!string.IsNullOrWhiteSpace(queue))
        {
            var name = _settings.Queues is { } allowed && !allowed.Contains(queue) ? Other
                : owner.Policy.Redaction.Redact(owner.Protection.Scrub(queue)) ?? ValueRedaction.RedactedValue;
            if (name != queue && name != Other) changed = [name];
            attributes.Add(new(Names.MessagingDestinationName, name));
        }
        _store.Add(TransactionsCompleted, 1, attributes.ToArray(), custom: true, changed);
        // An item from an earlier part of the run or from another job has no start here.
        if (item == null || !Taken.TryGetValue(item, out var start)) return;
        Taken.Remove(item);
        _store.Add(TransactionDuration, Math.Max(0, (context.EventTime - start.Value).TotalSeconds), attributes.ToArray(), custom: true, changed);
    }

    internal void Fault(ActivityFaultEvent fault, ExtensionDispatchTrackingParticipant owner)
    {
        if (owner.IsOff(fault.FaultSource.Id)) return;
        lock (_gate)
        {
            Protect(fault.Run, owner);
            // Rules that hide the events of an activity also hide which exception it threw.
            string raised = fault.Exception.TypeName;
            var type = owner.FaultDefinition(fault.FaultSource.Id) == null ? Other : owner.Policy.Redaction.Redact(raised) ?? Other;
            _store.Add(ActivityFaults, 1,
            [
                new(Names.ErrorType, type), new(Names.ActivityType, ActivityIdentity.ShortName(fault.FaultSource.TypeName)),
                new(Names.FaultKind, fault.Kind.ToString()), new(Names.FaultHandled, fault.Handled)
            ], custom: true, type == raised || type == Other ? null : [type]);
        }
    }

    /// <summary>False if the run has no room for this name or uses it with another instrument or unit.</summary>
    internal bool Record(Measurement value, RunContext run, ExtensionDispatchTrackingParticipant owner)
    {
        lock (_gate)
        {
            Protect(run, owner);
            return _store.Add(Instrument.Custom(value), value.Value, value.Attributes.ToArray(), custom: true, value.Changed);
        }
    }

    /// <summary>Everything new, or null if there is nothing or the last export was a short time ago.</summary>
    internal MetricExport? TryExport(RunContext run, ExtensionDispatchTrackingParticipant owner)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _exported) < _settings.ExportInterval.TotalMilliseconds) return null;
        lock (_gate) return Export(run, owner);
    }

    internal MetricExport? Finish(RunContext run, ExtensionDispatchTrackingParticipant owner, RunEnd end)
    {
        lock (_gate)
        {
            Join(run, owner);
            // The workflow that called this one contains its time, in this process or in another.
            if (owner.FirstEvent is { } first && run.IsChildExecutor != true && !_nested)
                _store.Add(JobDuration, Math.Max(0, (owner.LastEvent - first).TotalSeconds), WithFile(run,
                    new KeyValuePair<string, object>(Names.RunOutcome, end.Suspended ? "Suspended" : end.Outcome?.ToString() ?? "Unknown")));
            Leave();
            return Export(run, owner);
        }
    }

    // The job can become known later than the first activity.
    private void Join(RunContext run, ExtensionDispatchTrackingParticipant owner)
    {
        if (_joined != null || run.JobId is not { } job) return;
        _joined = (job, owner);
        _nested = !JobRuns.Enter(job, owner);
    }

    private void Leave()
    {
        if (_joined is { } joined) JobRuns.Leave(joined.Job, joined.Owner);
    }

    private MetricExport? Export(RunContext run, ExtensionDispatchTrackingParticipant owner)
    {
        Protect(run, owner);
        Interlocked.Exchange(ref _exported, Environment.TickCount64);
        return _store.Collect(DateTime.UtcNow) is { Count: > 0 } values
            ? new(_settings.Cumulative, _settings.Resource.ForMetrics(run, Slot), values) : null;
    }

    // A credential that the run learned since can be a part of an earlier text. A new binding has other rules.
    private void Protect(RunContext run, ExtensionDispatchTrackingParticipant owner)
    {
        var (secrets, scrub) = owner.Protection;
        if (ReferenceEquals(_run, run) && _secrets == secrets) return;
        Join(run, owner);
        if (_run != null) _store.Protect(ReferenceEquals(_run, run) ? scrub : null);
        (_run, _secrets) = (run, secrets);
    }

    private static KeyValuePair<string, object>[] WithFile(RunContext run, params KeyValuePair<string, object>[] attributes) =>
        run.WorkflowFileName is { } file ? [.. attributes, new KeyValuePair<string, object>(Names.WorkflowFile, file)] : attributes;

    /// <summary>Give the slot to the next run. Call it only after the last request has left.</summary>
    public void Dispose()
    {
        Leave();
        Slot.Release(_store.Exported);
    }
}

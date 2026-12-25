using System.Activities;
using System.ComponentModel;
using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>
/// Runs a body while the job holds a permit. Cancels the body when the permit is lost and releases it on
/// success, failure and cancellation. The job cannot be suspended inside the body.
/// </summary>
public abstract class CoordinationScope : CoordinationActivity
{
    internal const string BodyDescription = "Steps that run while this job holds the resource. They cannot suspend the job.";
    private static readonly SuspendGuard<CoordinationScope> Suspension = new("it holds a lock");
    // A definition does not change after its first run, so one check is enough. Empty means no problem.
    private string? _problem;

    private protected CoordinationScope() => Constraints.Add(Suspension.CreateConstraint());

    /// <summary>Steps that run while this job holds the resource. They cannot suspend the job.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Body?.Handler is null) metadata.AddValidationError($"'{DisplayName}' requires a Body.");
    }

    private protected override (string Primitive, string? Name, int Permits) Describe(NativeActivityContext context)
    {
        _problem ??= Suspension.Inspect(this) ?? string.Empty;
        return _problem.Length == 0 ? Identify(context) : throw new InvalidOperationException(_problem);
    }

    private protected abstract (string Primitive, string? Name, int Permits) Identify(NativeActivityContext context);

    private protected override void OnAcquired(NativeActivityContext context, LeaseRun run)
    {
        context.Properties.Add(run.Target.Key, run.Target);
        run.Body = context.ScheduleAction(Body, OnBody, OnFault);
        // The last scheduled child starts first, so the watch is ready before the body.
        run.Watch = Schedule(context, cancellation => run.Session.Lost.WaitAsync(cancellation), OnLost);
    }

    /// <summary>Called when the body ran to its end, before the permit is given back.</summary>
    private protected virtual void OnCompleted(NativeActivityContext context, LeaseRun run) { }

    private void OnLost(NativeActivityContext context, ActivityInstance watch)
    {
        if (watch.State == ActivityInstanceState.Closed) context.CancelChild(GetRun(context).Body);
    }

    private void OnFault(NativeActivityFaultContext context, Exception failure, ActivityInstance body)
    {
        GetRun(context).Failure = failure;
        // Stop the other branches of the body before another job can enter. OnBody runs after that.
        context.CancelChild(body);
        context.HandleFault();
    }

    private void OnBody(NativeActivityContext context, ActivityInstance body)
    {
        var run = GetRun(context);
        context.CancelChild(run.Watch);
        if (body.State == ActivityInstanceState.Closed && run.Failure is null) OnCompleted(context, run);
        Close(context, run);
    }
}

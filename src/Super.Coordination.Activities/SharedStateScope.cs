using System.Activities;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security;
using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>
/// Runs a body when a state that several steps or jobs share allows it. The scope holds nothing while the
/// body runs. The job cannot be suspended inside the body.
/// </summary>
public abstract class SharedStateScope : NativeActivity
{
    internal const string BodyDescription = "Steps that call the dependency. They cannot suspend the job.";

    private readonly Variable<StateRun?> _run = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly ActivityAction<Func<CancellationToken, Task>> _step = AsyncStep.Create();
    private static readonly SuspendGuard<SharedStateScope> Suspension = new("this scope runs");
    // A definition does not change after its first run, so one check is enough. Empty means no problem.
    private string? _problem;

    private protected SharedStateScope() => Constraints.Add(Suspension.CreateConstraint());

    /// <summary>Whether all jobs share the state or only the steps of this job. Defaults to all jobs.</summary>
    [Description(SharedState.SharedByDescription)]
    public StateSharing SharedBy { get; set; }

    /// <summary>Server that keeps the state for all jobs. Azure Blob is not supported.</summary>
    [Description(SharedState.ProviderDescription)]
    public CoordinationProvider Provider { get; set; }

    /// <summary>
    /// Connection string of the server. Read it from a Credential asset and never store it in the project.
    /// Leave it empty when only this job shares the state.
    /// </summary>
    [Description(SharedState.ConnectionStringDescription)]
    public InArgument<SecureString> ConnectionString { get; set; } = new();

    /// <summary>Steps that call the dependency. They cannot suspend the job.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <summary>Checks the inputs of the derived activity.</summary>
    private protected abstract StateRun Prepare(NativeActivityContext context);

    /// <summary>Called when the body is about to run.</summary>
    private protected virtual void OnEntering(NativeActivityContext context, StateRun run) { }

    /// <summary>Called when the server knows how the body ended, before the activity throws.</summary>
    private protected virtual void OnLeft(NativeActivityContext context, StateRun run) { }

    private protected SharedState Open(NativeActivityContext context, string primitive, string? name)
    {
        var state = SharedState.Create(context, DisplayName, primitive, name, SharedBy, Provider, ConnectionString.Get(context));
        return state.Target.Equals((context.Properties.Find(state.Target.Key) as StateRun)?.Target)
            ? throw new InvalidOperationException($"'{DisplayName}' is inside another scope for {state.Target}. Remove one of them.")
            : state;
    }

    private ActivityInstance Schedule(NativeActivityContext context, Func<CancellationToken, Task> work, CompletionCallback done) =>
        context.ScheduleAction(_step, work, done);

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        metadata.AddImplementationVariable(_run);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationDelegate(_step);
        metadata.AddDefaultExtensionProvider(static () => new CoordinationServices());
        if (Body?.Handler is null) metadata.AddValidationError($"'{DisplayName}' requires a Body.");
        if (SharedState.Problem(DisplayName, SharedBy, Provider, ConnectionString) is { } problem) metadata.AddValidationError(problem);
    }

    /// <inheritdoc />
    protected sealed override void Execute(NativeActivityContext context)
    {
        _problem ??= Suspension.Inspect(this) ?? string.Empty;
        if (_problem.Length > 0) throw new InvalidOperationException(_problem);
        var run = Prepare(context);
        // The run lives in this process only.
        _noPersist.Get(context).Enter(context);
        _run.Set(context, run);
        Schedule(context, run.AskAsync, OnAsked);
    }

    private void OnAsked(NativeActivityContext context, ActivityInstance step)
    {
        var run = _run.Get(context)!;
        // A timer can end a little early, so look at the clock again after it.
        if (!context.IsCancellationRequested && run.Failure is null && run.StartAt - run.Clock.Now is var wait && wait > TimeSpan.Zero)
        {
            if (!run.Waited)
                CoordinationDiagnostics.Log(context, TraceEventType.Information,
                    $"{DisplayName} waits {CoordinationActivity.Seconds(wait)} s for {run.Target}.");
            run.Waited = true;
            Schedule(context, cancellation => run.Clock.Delay(wait, cancellation), OnAsked);
            return;
        }
        // A circuit around this scope let the job in before the wait and can be open by now.
        if (run.Waited && !context.IsCancellationRequested && Circuits(context) is { Count: > 0 } circuits)
            Schedule(context, cancellation => run.AskAsync(circuits, DisplayName, cancellation), OnReady);
        else OnReady(context, step);
    }

    private static List<CircuitRun> Circuits(NativeActivityContext context) =>
        [.. context.Properties.Select(property => property.Value).OfType<CircuitRun>()];

    private void OnReady(NativeActivityContext context, ActivityInstance step)
    {
        var run = _run.Get(context)!;
        var busy = run.Failure is RateLimitExceededException or CircuitOpenException;
        var outcome = context.IsCancellationRequested ? "canceled" : busy ? "busy" : run.Failure is null ? "acquired" : "failed";
        CoordinationDiagnostics.Shared.Waited(run.Target, outcome, busy || run.Waited, 1, run.Elapsed);
        if (outcome != "acquired")
        {
            Close(context, run);
            return;
        }
        OnEntering(context, run);
        // This job can test the dependency of a circuit now that let it in before.
        if (run.Waited) Circuits(context).ForEach(circuit => circuit.ReportTest(context));
        context.Properties.Add(run.Target.Key, run);
        context.ScheduleAction(Body, OnBody, OnFault);
    }

    private void OnFault(NativeActivityFaultContext context, Exception failure, ActivityInstance body)
    {
        var run = _run.Get(context)!;
        (run.Failure, run.Succeeded) = (failure, false);
        // Stop the other branches of the body before its end is reported. OnBody runs after that.
        context.CancelChild(body);
        context.HandleFault();
    }

    private void OnBody(NativeActivityContext context, ActivityInstance body)
    {
        var run = _run.Get(context)!;
        if (body.State == ActivityInstanceState.Closed && run.Failure is null) run.Succeeded = true;
        Close(context, run);
    }

    private void Close(NativeActivityContext context, StateRun run)
    {
        (run.Closing, run.Canceled) = (true, context.IsCancellationRequested);
        Schedule(context, _ => run.LeaveAsync(), OnClosed);
    }

    private void OnClosed(NativeActivityContext context, ActivityInstance step)
    {
        var run = _run.Get(context)!;
        OnLeft(context, run);
        // An exception from a canceled activity would abort the whole workflow.
        if (context.IsCancellationRequested) context.MarkCanceled();
        else if (run.Failure is not null) ExceptionDispatchInfo.Throw(run.Failure);
    }

    /// <inheritdoc />
    protected override void Cancel(NativeActivityContext context)
    {
        // The default would refuse to schedule the report. A report that is already scheduled must still run.
        var run = _run.Get(context)!;
        if (run.Closing) run.Hurry();
        else context.CancelChildren();
    }

    /// <inheritdoc />
    protected override void Abort(NativeActivityAbortContext context)
    {
        // The workflow is over and cannot run another step. Report in the background.
        if (_run.Get(context) is { } run)
        {
            // The closing step may not have started yet. The body has ended by then, so its result counts.
            if (!run.Closing) run.Canceled = true;
            run.LeaveAsync().Forget();
        }
        base.Abort(context);
    }
}

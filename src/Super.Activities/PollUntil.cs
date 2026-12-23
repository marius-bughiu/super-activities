using System.Activities;
using System.Activities.Statements;
using System.ComponentModel;

namespace Super.Activities;

/// <summary>
/// Repeats an action until a condition accepts the value it produced or the timeout ends the scope.
/// Schedules a cancellable workflow delay between checks. Keep the action safe to repeat.
/// </summary>
/// <typeparam name="T">Type of the value read after each check and returned in <see cref="Result"/>.</typeparam>
[DisplayName("Poll Until")]
[Description("Repeats a check with a bounded delay until its condition is met or the timeout is reached.")]
public sealed class PollUntil<T> : NativeActivity
{
    internal const string BodyDescription = "Action that reads the current state. Choose steps that can safely run more than once.";
    internal const string ValueDescription = "Value to check, evaluated after each successful body. Usually a variable that the body sets.";
    internal const string ConditionDescription = "Boolean activity evaluated after each value. True ends the scope. False requests another check.";
    internal const string TimeoutDescription = "Overall time budget including checks and waits. Must be positive. No check starts after it. A running check is not stopped.";
    internal const string InitialDelayDescription = "First wait for fixed and exponential backoff, or the lower bound for jitter. Must be positive.";
    internal const string NotReadyOnDescription = "Exception types that count as not ready yet. Enter full names separated by commas, semicolons or new lines. Empty lets every error end the scope.";
    internal const string ThrowOnTimeoutDescription = "Raise a TimeoutException when the timeout is reached. Turn this off to continue and check Timed Out instead.";
    internal const string IncludeLastValueDescription = "Add a shortened last value to the timeout error. Robot and Orchestrator logs can store that text. Leave this off for sensitive values.";
    internal const string ResultDescription = "Most recent value, also after a timeout. A failed check keeps the previous value.";
    internal const string AttemptsDescription = "Number of times the body started, including the first check.";
    internal const string ElapsedDescription = "Time since the scope started, updated after each check and at the timeout.";
    internal const string TimedOutDescription = "True if the timeout was reached before the condition was met.";

    /// <summary>The workflow action executed once per check.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <summary>Expression scheduled anew after the body succeeds.</summary>
    [Description(ValueDescription)]
    public Activity<T>? Value { get; set; }

    /// <summary>Test scheduled anew after each value. It can read the variable bound to <see cref="Result"/>.</summary>
    [Description(ConditionDescription)]
    public Activity<bool>? Condition { get; set; }

    /// <summary>Overall duration. Defaults to one minute.</summary>
    [Description(TimeoutDescription)]
    public InArgument<TimeSpan> Timeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Delay strategy. Defaults to exponential backoff.</summary>
    [Description(RetryWithBackoff.StrategyDescription)]
    public BackoffStrategy Strategy { get; set; } = BackoffStrategy.Exponential;

    /// <summary>Initial wait. Defaults to one second.</summary>
    [Description(InitialDelayDescription)]
    public InArgument<TimeSpan> InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum wait between checks. Defaults to ten seconds.</summary>
    [Description(RetryWithBackoff.MaxDelayDescription)]
    public InArgument<TimeSpan> MaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Fully qualified exception type names to treat as not ready yet. Empty propagates every error.</summary>
    [Description(NotReadyOnDescription)]
    public InArgument<string> NotReadyOn { get; set; } = new();

    /// <summary>Raise a <see cref="TimeoutException"/> at the timeout. Defaults to true.</summary>
    [Description(ThrowOnTimeoutDescription)]
    public InArgument<bool> ThrowOnTimeout { get; set; } = true;

    /// <summary>Name the last value in the timeout error. Defaults to false because errors reach logs.</summary>
    [Description(IncludeLastValueDescription)]
    public InArgument<bool> IncludeLastValue { get; set; } = false;

    /// <summary>The most recent value. The default of <typeparamref name="T"/> if no check returned one.</summary>
    [Description(ResultDescription)]
    public OutArgument<T> Result { get; set; } = new();

    /// <summary>Number of body executions started by this run.</summary>
    [Description(AttemptsDescription)]
    public OutArgument<int> Attempts { get; set; } = new();

    /// <summary>Time spent in the scope, measured with a monotonic clock.</summary>
    [Description(ElapsedDescription)]
    public OutArgument<TimeSpan> Elapsed { get; set; } = new();

    /// <summary>Whether the timeout was reached. Also set before the exception is raised.</summary>
    [Description(TimedOutDescription)]
    public OutArgument<bool> TimedOut { get; set; } = new();

    private readonly Variable<Run> _run = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly Variable<TimeSpan> _wait = new();
    private readonly Delay _pause;

    /// <summary>Creates a polling scope with its own delay timer.</summary>
    public PollUntil()
    {
        // The runtime default for a generic activity includes the type argument.
        DisplayName = "Poll Until";
        _pause = new Delay { Duration = _wait };
    }

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Body?.Handler == null) metadata.AddValidationError("Poll Until requires a Body action.");
        if (Value == null) metadata.AddValidationError("Poll Until requires a Value.");
        if (Condition == null) metadata.AddValidationError("Poll Until requires a Condition.");
        metadata.AddImplementationVariable(_run);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationVariable(_wait);
        metadata.AddImplementationChild(_pause);
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        if (Timeout.Get(context) <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(Timeout));
        // Without a pause the scope would spin until the timeout.
        Backoff.Validate(Strategy, InitialDelay.Get(context), MaxDelay.Get(context), requireDelay: true);

        // A live exception and monotonic clock cannot be persisted across executor processes.
        _noPersist.Get(context).Enter(context);
        var run = new Run(context.GetExtension<MonotonicClock>() ?? new());
        _run.Set(context, run);
        Result.Set(context, default!);
        Elapsed.Set(context, TimeSpan.Zero);
        TimedOut.Set(context, false);
        Check(context, run);
    }

    private void Check(NativeActivityContext context, Run run)
    {
        run.CheckFailed = false;
        Attempts.Set(context, ++run.Attempts);
        context.ScheduleAction(Body, OnBody, OnFault);
    }

    private void OnBody(NativeActivityContext context, ActivityInstance child)
    {
        if (Succeeded(context, child)) context.ScheduleActivity(Value, OnValue, OnFault);
    }

    private void OnValue(NativeActivityContext context, ActivityInstance child, T value)
    {
        if (!Succeeded(context, child)) return;
        var run = _run.Get(context);
        run.HasValue = true;
        run.LastValue = value;
        Result.Set(context, value);
        context.ScheduleActivity(Condition, OnCondition, OnFault);
    }

    private void OnCondition(NativeActivityContext context, ActivityInstance child, bool ready)
    {
        // A check that started in time can still succeed after the timeout.
        if (Succeeded(context, child) && !ready) NotReady(context, _run.Get(context));
    }

    // Reports whether the check can go on after one of its steps. A listed failure ends the check.
    private bool Succeeded(NativeActivityContext context, ActivityInstance child)
    {
        if (Stopped(context)) return false;
        var run = _run.Get(context);
        Elapsed.Set(context, run.Elapsed);
        if (!run.CheckFailed && child.State == ActivityInstanceState.Closed) return true;
        NotReady(context, run);
        return false;
    }

    private void OnFault(NativeActivityFaultContext context, Exception failure, ActivityInstance child)
    {
        var run = _run.Get(context);
        Elapsed.Set(context, run.Elapsed);
        // A stopped scope ends as canceled. Workflow Foundation aborts the whole workflow for an error that
        // leaves a canceled activity, without running Finally blocks. Accept that only for business and fatal errors.
        var handled = context.IsCancellationRequested ? !RetryFilter.IsBusinessOrFatal(failure)
            : RetryFilter.Lists(failure, NotReadyOn.Get(context));
        // Let WF propagate the original fault directly to the enclosing Try Catch.
        if (!handled) return;
        run.LastFailure = failure;
        run.CheckFailed = true;
        // A nested fault can leave the enclosing Sequence running. Cancel it before
        // handling the fault so it cannot execute later steps or report success.
        context.CancelChild(child);
        context.HandleFault();
    }

    private void NotReady(NativeActivityContext context, Run run)
    {
        var remaining = Timeout.Get(context) - run.Elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            ReachTimeout(context, run);
            return;
        }
        run.Delay = Backoff.Next(Strategy, run.Attempts, InitialDelay.Get(context), MaxDelay.Get(context),
            run.Delay, Random.Shared);
        // Cut the last wait to the remaining time. No check follows it.
        run.EndsAfterWait = run.Delay >= remaining;
        var wait = run.EndsAfterWait ? remaining : run.Delay;
        WaitDiagnostics.Poll.Record(context, run.Attempts, wait, Strategy, run.CheckFailed ? run.LastFailure : null);
        _wait.Set(context, wait);
        context.ScheduleActivity(_pause, OnDelay);
    }

    private void OnDelay(NativeActivityContext context, ActivityInstance child)
    {
        if (Stopped(context)) return;
        var run = _run.Get(context);
        // Timers can fire slightly early or much later than requested. Neither may start a check past the timeout.
        if (run.EndsAfterWait || run.Elapsed >= Timeout.Get(context)) ReachTimeout(context, run);
        else Check(context, run);
    }

    // A step can still finish normally after a stop. The scope must not report that as success.
    private static bool Stopped(NativeActivityContext context)
    {
        if (!context.IsCancellationRequested) return false;
        context.MarkCanceled();
        return true;
    }

    private void ReachTimeout(NativeActivityContext context, Run run)
    {
        var (timeout, elapsed) = (Timeout.Get(context), run.Elapsed);
        // The timer of the last wait can fire slightly early. The scope has still used its whole budget.
        Elapsed.Set(context, elapsed < timeout ? timeout : elapsed);
        TimedOut.Set(context, true);
        if (!ThrowOnTimeout.Get(context)) return;
        var value = !run.HasValue ? "No check returned a value"
            : IncludeLastValue.Get(context) ? "Last value: " + ValueText.Describe(run.LastValue)
            : $"Last value type: {run.LastValue?.GetType() ?? typeof(T)}";
        throw new TimeoutException(FormattableString.Invariant(
            $"Poll Until reached its timeout of {timeout:c} without meeting the condition. Attempts: {run.Attempts}. {value}."),
            run.LastFailure);
    }

    private sealed class Run(MonotonicClock clock)
    {
        private readonly TimeSpan _start = clock.Now;
        internal int Attempts;
        internal TimeSpan Delay;
        internal bool EndsAfterWait;
        internal bool CheckFailed;
        internal bool HasValue;
        internal T? LastValue;
        internal Exception? LastFailure;
        internal TimeSpan Elapsed => clock.Now - _start;
    }
}

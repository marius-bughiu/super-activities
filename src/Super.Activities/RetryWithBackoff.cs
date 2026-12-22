using System.Activities;
using System.Activities.Statements;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Super.Activities;

/// <summary>
/// Runs an action until it succeeds and its optional condition holds. Schedules cleanup
/// and a cancellable workflow delay between attempts. Keep the action safe to repeat.
/// </summary>
[DisplayName("Retry With Backoff")]
[Description("Retries a workflow step with a bounded delay until it succeeds and its optional condition is met.")]
public sealed class RetryWithBackoff : NativeActivity
{
    internal const string BodyDescription = "Action to repeat. Choose steps that can safely run more than once.";
    internal const string ConditionDescription = "Optional Boolean activity evaluated after each successful body. False requests another attempt.";
    internal const string BeforeRetryDescription = "Optional cleanup before each retry delay. A cleanup error ends the scope immediately.";
    internal const string MaxAttemptsDescription = "Total number of attempts including the first. Use 1 to run only once.";
    internal const string StrategyDescription = "Choose a fixed wait, a doubling wait or decorrelated jitter based on the previous wait.";
    internal const string InitialDelayDescription = "First wait for fixed and exponential backoff, or the positive lower bound for jitter.";
    internal const string MaxDelayDescription = "Upper limit for each wait. Must be at least the initial delay.";
    internal const string DeadlineDescription = "Overall time budget including work, conditions, cleanup and waits. Zero disables the deadline.";
    internal const string RetryOnDescription = "Retry only these exception types. Enter full names separated by commas, semicolons or new lines. Empty allows all eligible errors.";
    internal const string NeverRetryOnDescription = "Exception types to propagate without retrying. Full names include derived types and take priority over Retry On.";
    internal const string StopOnBusinessExceptionDescription = "End retries when a UiPath business rule exception is thrown, including inside another exception.";
    internal const string ContinueOnErrorDescription = "Suppress the final body, condition or timeout error. Cleanup errors still propagate.";
    internal const string AttemptsDescription = "Number of times the body started, including the first attempt.";
    internal const string LastExceptionDescription = "Most recent failure, even after a later success. Nothing if there was no exception. May contain sensitive details.";

    /// <summary>The workflow action executed once per attempt.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <summary>Optional test scheduled anew after the body succeeds.</summary>
    [Description(ConditionDescription)]
    public System.Activities.Activity<bool>? Condition { get; set; }

    /// <summary>Optional cleanup scheduled before the next delay.</summary>
    [Description(BeforeRetryDescription)]
    public ActivityAction? BeforeRetry { get; set; }

    /// <summary>Maximum total body executions. Defaults to three.</summary>
    [Description(MaxAttemptsDescription)]
    public InArgument<int> MaxAttempts { get; set; } = 3;

    /// <summary>Delay strategy. Defaults to exponential backoff.</summary>
    [Description(StrategyDescription)]
    public BackoffStrategy Strategy { get; set; } = BackoffStrategy.Exponential;

    /// <summary>Initial wait. Defaults to one second.</summary>
    [Description(InitialDelayDescription)]
    public InArgument<TimeSpan> InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum wait between attempts. Defaults to thirty seconds.</summary>
    [Description(MaxDelayDescription)]
    public InArgument<TimeSpan> MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Optional overall duration. Zero means no time limit.</summary>
    [Description(DeadlineDescription)]
    public InArgument<TimeSpan> Deadline { get; set; } = TimeSpan.Zero;

    /// <summary>Allow-list of fully qualified exception type names. Empty allows all eligible failures.</summary>
    [Description(RetryOnDescription)]
    public InArgument<string> RetryOn { get; set; } = new();

    /// <summary>Excluded exception types. Takes precedence over <see cref="RetryOn"/>.</summary>
    [Description(NeverRetryOnDescription)]
    public InArgument<string> NeverRetryOn { get; set; } = new();

    /// <summary>Stop immediately on a UiPath business exception. Defaults to true.</summary>
    [Description(StopOnBusinessExceptionDescription)]
    public InArgument<bool> StopOnBusinessException { get; set; } = true;

    /// <summary>Return the final failure through LastException without throwing it. Defaults to false.</summary>
    [Description(ContinueOnErrorDescription)]
    public InArgument<bool> ContinueOnError { get; set; } = false;

    /// <summary>Number of body executions started by this run.</summary>
    [Description(AttemptsDescription)]
    public OutArgument<int> Attempts { get; set; } = new();

    /// <summary>The last exception observed, including a failure followed by a successful attempt.</summary>
    [Description(LastExceptionDescription)]
    public OutArgument<Exception?> LastException { get; set; } = new();

    private readonly Variable<Run> _run = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly Variable<TimeSpan> _wait = new();
    private readonly Variable<TimeSpan> _budget = new();
    private readonly Delay _pause;
    private readonly Delay _timer;

    /// <summary>Creates a retry scope with independent delay and deadline timers.</summary>
    public RetryWithBackoff()
    {
        DisplayName = "Retry With Backoff";
        _pause = new Delay { Duration = _wait };
        _timer = new Delay { Duration = _budget };
    }

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Body?.Handler == null) metadata.AddValidationError("Retry With Backoff requires a Body action.");
        metadata.AddImplementationVariable(_run);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationVariable(_wait);
        metadata.AddImplementationVariable(_budget);
        metadata.AddImplementationChild(_pause);
        metadata.AddImplementationChild(_timer);
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        var maxAttempts = MaxAttempts.Get(context);
        var deadline = Deadline.Get(context);
        var initial = InitialDelay.Get(context);
        var maximum = MaxDelay.Get(context);
        if (maxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(MaxAttempts));
        if (deadline < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(Deadline));
        if (initial < TimeSpan.Zero || (Strategy == BackoffStrategy.DecorrelatedJitter && initial == TimeSpan.Zero))
            throw new ArgumentOutOfRangeException(nameof(InitialDelay));
        if (maximum < initial) throw new ArgumentOutOfRangeException(nameof(MaxDelay));
        if (!Enum.IsDefined(Strategy)) throw new ArgumentOutOfRangeException(nameof(Strategy));

        // A live exception and monotonic clock cannot be persisted across executor processes.
        _noPersist.Get(context).Enter(context);
        var run = new Run(deadline);
        _run.Set(context, run);
        LastException.Set(context, null);
        Start(context, run);
        if (deadline > TimeSpan.Zero)
        {
            _budget.Set(context, deadline);
            context.ScheduleActivity(_timer, OnDeadline);
        }
    }

    private void Start(NativeActivityContext context, Run run)
    {
        Attempts.Set(context, ++run.Attempts);
        context.ScheduleAction(Body, OnBody, OnFault);
    }

    private void OnBody(NativeActivityContext context, ActivityInstance child)
    {
        if (Stopped(context)) return;
        if (_run.Get(context).AttemptFailed || child.State != ActivityInstanceState.Closed) Retry(context);
        else if (Condition != null) context.ScheduleActivity(Condition, OnCondition, OnFault);
        else Finish(context);
    }

    private void OnCondition(NativeActivityContext context, ActivityInstance child, bool result)
    {
        if (Stopped(context)) return;
        if (!_run.Get(context).AttemptFailed && child.State == ActivityInstanceState.Closed && result) Finish(context);
        else Retry(context);
    }

    private void OnFault(NativeActivityFaultContext context, Exception failure, ActivityInstance child)
    {
        var run = _run.Get(context);
        run.LastFailure = failure;
        run.AttemptFailed = true;
        LastException.Set(context, failure);
        if (context.IsCancellationRequested || run.TimedOut)
        {
            context.HandleFault();
            return;
        }

        if (run.Attempts >= MaxAttempts.Get(context) ||
            !RetryFilter.Allows(failure, RetryOn.Get(context), NeverRetryOn.Get(context), StopOnBusinessException.Get(context)))
        {
            // Let WF propagate the original fault directly to the enclosing Try Catch.
            if (!ContinueOnError.Get(context)) return;
            Finish(context);
        }
        // A nested fault can leave the enclosing Sequence running. Cancel it before
        // handling the fault so it cannot execute later steps or report success.
        context.CancelChild(child);
        context.HandleFault();
    }

    private void Retry(NativeActivityContext context)
    {
        var run = _run.Get(context);
        if (run.Attempts >= MaxAttempts.Get(context))
        {
            Fail(context, new TimeoutException("Retry With Backoff exhausted its attempts without meeting the condition."));
            return;
        }
        run.Delay = Backoff.Next(Strategy, run.Attempts, InitialDelay.Get(context), MaxDelay.Get(context),
            run.Delay, Random.Shared);
        if (!run.Fits(run.Delay)) DeadlineReached(context, run);
        else if (BeforeRetry?.Handler != null) context.ScheduleAction(BeforeRetry, OnCleanup);
        else Wait(context, run);
    }

    private void OnCleanup(NativeActivityContext context, ActivityInstance child)
    {
        if (Stopped(context) || child.State != ActivityInstanceState.Closed) return;
        var run = _run.Get(context);
        if (!run.Fits(run.Delay)) DeadlineReached(context, run);
        else Wait(context, run);
    }

    private void Wait(NativeActivityContext context, Run run)
    {
        RetryDiagnostics.Shared.Record(context, run.Attempts, run.Delay, Strategy, run.AttemptFailed ? run.LastFailure : null);
        run.AttemptFailed = false;
        _wait.Set(context, run.Delay);
        context.ScheduleActivity(_pause, OnDelay);
    }

    private void OnDelay(NativeActivityContext context, ActivityInstance child)
    {
        if (!Stopped(context) && child.State == ActivityInstanceState.Closed) Start(context, _run.Get(context));
    }

    private void OnDeadline(NativeActivityContext context, ActivityInstance child)
    {
        var run = _run.Get(context);
        if (run.Finished || context.IsCancellationRequested || child.State != ActivityInstanceState.Closed) return;
        run.TimedOut = true;
        // Allow cancellable children to unwind before reporting the timeout.
        context.CancelChildren();
    }

    private bool Stopped(NativeActivityContext context)
    {
        var run = _run.Get(context);
        if (context.IsCancellationRequested || run.Finished) return true;
        if (!run.TimedOut && run.Fits(TimeSpan.Zero)) return false;
        DeadlineReached(context, run);
        return true;
    }

    private void DeadlineReached(NativeActivityContext context, Run run) =>
        Fail(context, run.LastFailure ?? new TimeoutException("Retry With Backoff reached its deadline."));

    private void Fail(NativeActivityContext context, Exception failure)
    {
        LastException.Set(context, failure);
        Finish(context);
        if (!ContinueOnError.Get(context)) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void Finish(NativeActivityContext context)
    {
        _run.Get(context).Finished = true;
        context.CancelChildren();
    }

    private sealed class Run(TimeSpan budget)
    {
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        internal int Attempts;
        internal TimeSpan Delay;
        internal Exception? LastFailure;
        internal bool AttemptFailed;
        internal bool TimedOut;
        internal bool Finished;
        internal bool Fits(TimeSpan duration) => budget == TimeSpan.Zero || duration < budget - _elapsed.Elapsed;
    }
}

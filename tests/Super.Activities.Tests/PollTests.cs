using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Security;
using Xunit;

namespace Super.Activities.Tests;

public sealed class PollTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    // Reads "value 1", "value 2" and so on, one per check. Checks start at 0, 2 and 4 seconds.
    private static PollUntil<string> Scope(Func<string, bool> ready, Action? body = null)
    {
        var checks = 0;
        return new()
        {
            Body = new ActivityAction { Handler = new Step(() => { checks++; body?.Invoke(); }) },
            Value = new Read<string>(() => $"value {checks}"),
            Condition = new Read<bool>(() => ready($"value {checks}")),
            Timeout = Timeout,
            Strategy = BackoffStrategy.Fixed,
            InitialDelay = Seconds(2)
        };
    }

    private static Task<WorkflowApplicationCompletedEventArgs> Run(Activity workflow, ManualTimers? timers = null)
    {
        timers ??= new();
        return new Job(workflow, timers).RunToEnd(timers);
    }

    [Fact]
    public async Task ConditionThatHoldsOnTheThirdCheckReturnsTheThirdValue()
    {
        var scope = Scope(value => value == "value 3");
        scope.Strategy = BackoffStrategy.Exponential;
        scope.InitialDelay = Seconds(1);
        var timers = new ManualTimers();
        var job = await Run(scope, timers);

        Assert.Equal(ActivityInstanceState.Closed, job.CompletionState);
        Assert.Equal("value 3", job.Outputs["Result"]);
        Assert.Equal(3, job.Outputs["Attempts"]);
        Assert.Equal(Seconds(3), job.Outputs["Elapsed"]);
        Assert.Equal(false, job.Outputs["TimedOut"]);
        Assert.Equal([Seconds(1), Seconds(2)], timers.Waits);
    }

    [Fact]
    public async Task FirstCheckRunsAtOnceAndNeedsNoWait()
    {
        var timers = new ManualTimers();
        var job = await Run(Scope(_ => true), timers);
        Assert.Equal("value 1", job.Outputs["Result"]);
        Assert.Equal(1, job.Outputs["Attempts"]);
        Assert.Equal(TimeSpan.Zero, job.Outputs["Elapsed"]);
        Assert.Empty(timers.Waits);
    }

    [Theory]
    [InlineData(false, "Last value type: System.String.")]
    [InlineData(true, "Last value: \"value 3\".")]
    public async Task TimeoutCutsTheLastWaitAndNamesTheAttempts(bool includeValue, string value)
    {
        var scope = Scope(_ => false);
        scope.IncludeLastValue = includeValue;
        var timers = new ManualTimers();
        var job = await Run(scope, timers);

        var error = Assert.IsType<TimeoutException>(job.TerminationException);
        Assert.Equal("Poll Until reached its timeout of 00:00:05 without meeting the condition. Attempts: 3. " + value,
            error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal([Seconds(2), Seconds(2), Seconds(1)], timers.Waits);
    }

    [Fact]
    public async Task TimeoutErrorNamesTheTypeOfASensitiveValue()
    {
        using var secret = new SecureString();
        var job = await Run(new PollUntil<object>
        {
            Body = new ActivityAction { Handler = new Step(() => { }) },
            Value = new Read<object>(() => secret),
            Condition = new Literal<bool>(false),
            IncludeLastValue = true
        });
        Assert.EndsWith("Last value: [System.Security.SecureString].", job.TerminationException.Message);
    }

    [Fact]
    public async Task SuppressedTimeoutReturnsTheLastValue()
    {
        var scope = Scope(_ => false);
        scope.ThrowOnTimeout = false;
        var job = await Run(scope);

        Assert.Equal(ActivityInstanceState.Closed, job.CompletionState);
        Assert.Equal(true, job.Outputs["TimedOut"]);
        Assert.Equal("value 3", job.Outputs["Result"]);
        Assert.Equal(3, job.Outputs["Attempts"]);
        Assert.Equal(Timeout, job.Outputs["Elapsed"]);
    }

    [Theory]
    [InlineData(BackoffStrategy.Fixed)]
    [InlineData(BackoffStrategy.Exponential)]
    [InlineData(BackoffStrategy.DecorrelatedJitter)]
    public async Task EveryStrategyEndsAtTheTimeout(BackoffStrategy strategy)
    {
        var scope = Scope(_ => false);
        scope.Strategy = strategy;
        scope.Timeout = TimeSpan.FromMinutes(1);
        scope.MaxDelay = Seconds(7);
        scope.ThrowOnTimeout = false;
        var timers = new ManualTimers();
        var job = await Run(scope, timers);

        Assert.Equal(TimeSpan.FromMinutes(1), job.Outputs["Elapsed"]);
        Assert.Equal(TimeSpan.FromMinutes(1), timers.Waits.Aggregate((sum, wait) => sum + wait));
        Assert.Equal(timers.Waits.Count, job.Outputs["Attempts"]);
        Assert.All(timers.Waits.SkipLast(1), wait => Assert.InRange(wait, Seconds(2), Seconds(7)));
    }

    [Theory]
    [InlineData(-0.5, 3, 5)]
    [InlineData(0, 3, 5)]
    [InlineData(2.9, 2, 7.9)]
    [InlineData(3, 1, 5)]
    [InlineData(600, 1, 602)]
    public async Task InexactTimersCannotStartACheckAfterTheTimeout(double late, int checks, double elapsed)
    {
        var scope = Scope(_ => false);
        scope.ThrowOnTimeout = false;
        var job = await Run(scope, new ManualTimers { Late = Seconds(late) });
        Assert.Equal(checks, job.Outputs["Attempts"]);
        Assert.Equal(true, job.Outputs["TimedOut"]);
        // A timed out scope never reports less than its timeout, even if the last timer fired early.
        Assert.Equal(Seconds(elapsed), job.Outputs["Elapsed"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunningCheckFinishesAfterTheTimeoutAndCanStillSucceed(bool ready)
    {
        var timers = new ManualTimers();
        var scope = Scope(_ => ready, () => timers.Clock.Advance(Seconds(8)));
        scope.ThrowOnTimeout = false;
        var job = await Run(scope, timers);

        Assert.Equal("value 1", job.Outputs["Result"]);
        Assert.Equal(!ready, job.Outputs["TimedOut"]);
        Assert.Equal(1, job.Outputs["Attempts"]);
        Assert.Equal(Seconds(8), job.Outputs["Elapsed"]);
        Assert.Empty(timers.Waits);
    }

    [Fact]
    public async Task CatchCanReadTheOutputsOfATimeout()
    {
        var value = new Variable<string>();
        var attempts = new Variable<int>();
        var elapsed = new Variable<TimeSpan>();
        var timedOut = new Variable<bool>();
        var scope = Scope(_ => false);
        (scope.Result, scope.Attempts, scope.Elapsed, scope.TimedOut) = (value, attempts, elapsed, timedOut);
        var seen = false;
        await Run(new Sequence
        {
            Variables = { value, attempts, elapsed, timedOut },
            Activities =
            {
                new TryCatch { Try = scope, Catches = { new Catch<TimeoutException> { Action = new() } } },
                new If
                {
                    Condition = new InArgument<bool>(c => value.Get(c) == "value 3" && attempts.Get(c) == 3 &&
                        elapsed.Get(c) == Timeout && timedOut.Get(c)),
                    Then = new Step(() => seen = true)
                }
            }
        });
        Assert.True(seen);
    }

    [Fact]
    public async Task SecondRunStartsWithClearedOutputs()
    {
        var value = new Variable<string>("Value", "stale");
        var elapsed = new Variable<TimeSpan>("Elapsed", Timeout);
        var timedOut = new Variable<bool>("TimedOut", true);
        var scope = Scope(_ => true);
        (scope.Result, scope.Elapsed, scope.TimedOut) = (value, elapsed, timedOut);
        var cleared = false;
        scope.Body!.Handler = new If
        {
            Condition = new InArgument<bool>(c => value.Get(c) == null && elapsed.Get(c) == TimeSpan.Zero && !timedOut.Get(c)),
            Then = new Step(() => cleared = true)
        };
        await Run(new Sequence { Variables = { value, elapsed, timedOut }, Activities = { scope } });
        Assert.True(cleared);
    }

    [Fact]
    public async Task ConditionCanReadTheVariableBoundToTheResult()
    {
        var status = new Variable<string>();
        var scope = Scope(_ => throw new InvalidOperationException("unexpected condition"));
        scope.Result = status;
        scope.Condition = new LambdaValue<bool>(c => status.Get(c) == "value 2");
        var timers = new ManualTimers();
        var job = await Run(new Sequence { Variables = { status }, Activities = { scope } }, timers);
        Assert.Equal(ActivityInstanceState.Closed, job.CompletionState);
        Assert.Single(timers.Waits);
    }

    [Fact]
    public async Task CachedDefinitionKeepsConcurrentRunsSeparate()
    {
        var scope = new PollUntil<Guid>
        {
            Body = new ActivityAction { Handler = new Step(() => { }) },
            Value = new Read<Guid>(Guid.NewGuid),
            Condition = new Literal<bool>(false),
            Timeout = Seconds(2),
            ThrowOnTimeout = false
        };
        var jobs = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Run(scope)));
        Assert.All(jobs, job => Assert.Equal(2, job.Outputs["Attempts"]));
        Assert.Distinct(jobs.Select(job => job.Outputs["Result"]));
    }

    [Fact]
    public void RealClockAndTimerEndTheScope()
    {
        var scope = Scope(_ => false);
        scope.Timeout = TimeSpan.FromMilliseconds(30);
        scope.InitialDelay = TimeSpan.FromMilliseconds(10);
        scope.ThrowOnTimeout = false;
        var outputs = WorkflowInvoker.Invoke(scope, Job.Limit);
        Assert.Equal(true, outputs["TimedOut"]);
        Assert.InRange((TimeSpan)outputs["Elapsed"], TimeSpan.FromMilliseconds(30), Job.Limit);
    }

    [Fact]
    public void RequiresABodyAValueAndACondition()
    {
        foreach (var body in new ActivityAction?[] { null, new() })
        {
            var errors = ActivityValidationServices.Validate(new PollUntil<string> { Body = body }).Errors.Select(e => e.Message);
            Assert.Equal(["Poll Until requires a Body action.", "Poll Until requires a Value.", "Poll Until requires a Condition."],
                errors);
        }
        Assert.Empty(ActivityValidationServices.Validate(Scope(_ => true)).Errors);
    }

    [Theory]
    [InlineData("Timeout", 0)]
    [InlineData("Timeout", -1)]
    [InlineData("InitialDelay", 0)]
    [InlineData("InitialDelay", -1)]
    [InlineData("MaxDelay", 1)]
    [InlineData("Strategy", 999)]
    public async Task InvalidSettingsFailBeforeTheFirstCheck(string argument, int value)
    {
        var scope = Scope(_ => true, () => throw new InvalidOperationException("unexpected check"));
        scope.ThrowOnTimeout = false;
        switch (argument)
        {
            case "Timeout": scope.Timeout = TimeSpan.FromTicks(value); break;
            case "InitialDelay": scope.InitialDelay = TimeSpan.FromTicks(value); break;
            case "MaxDelay": scope.MaxDelay = Seconds(value); break;
            case "Strategy": scope.Strategy = (BackoffStrategy)value; break;
        }
        var job = await Run(scope);
        Assert.Equal(argument, Assert.IsType<ArgumentOutOfRangeException>(job.TerminationException).ParamName);
    }
}

using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Activities.Tests;

public sealed class RetryCancellationTests
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(3);

    [Theory]
    [InlineData("body", true)]
    [InlineData("condition", true)]
    [InlineData("cleanup", true)]
    [InlineData("delay", true)]
    [InlineData("delay", false)]
    public async Task StopCancelsPendingWorkWithoutAnotherAttempt(string phase, bool withDeadline)
    {
        var steps = new List<string>();
        ActivityAction Record(string name)
        {
            var sequence = new Sequence { Activities = { new Step(() => steps.Add(name)) } };
            if (phase == name) sequence.Activities.Add(new Delay { Duration = Pause });
            return new ActivityAction { Handler = sequence };
        }

        var scope = new RetryWithBackoff
        {
            Body = Record("body"),
            Condition = new Check(steps, phase == "condition"),
            BeforeRetry = Record("cleanup"),
            InitialDelay = Pause,
            MaxDelay = Pause,
            Deadline = withDeadline ? Deadline : TimeSpan.Zero,
            ContinueOnError = withDeadline
        };
        var job = new Job(scope);
        await job.RunToIdle();
        job.App.Cancel(Job.Limit);
        var result = await job.Completed;

        Assert.Equal(ActivityInstanceState.Canceled, result.CompletionState);
        Assert.Null(result.TerminationException);
        string[] expected = phase switch
        {
            "body" => ["body"],
            "condition" => ["body", "condition"],
            _ => ["body", "condition", "cleanup"]
        };
        Assert.Equal(expected, steps);
    }

    [Fact]
    public async Task WorkflowDelaysDoubleUntilTheyReachTheConfiguredMaximum()
    {
        var attempts = 0;
        var scope = new RetryWithBackoff
        {
            Body = new ActivityAction
            {
                Handler = new Step(() => { if (++attempts < 6) throw new IOException(); })
            },
            MaxAttempts = 6,
            InitialDelay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(10),
            Strategy = BackoffStrategy.Exponential
        };
        var timers = new ManualTimers();
        var job = new Job(scope, timers);
        await job.RunToIdle();
        int[] delays = [1, 2, 4, 8, 10];
        for (var index = 0; index < delays.Length; index++)
        {
            Assert.Equal(index + 1, attempts);
            Assert.Equal(index + 1, timers.Waits.Count);
            var pending = timers[TimeSpan.FromSeconds(delays[index])];
            if (index == delays.Length - 1) job.Resume(pending);
            else await job.RunToIdle(pending);
        }
        var result = await job.Completed;

        Assert.Equal(ActivityInstanceState.Closed, result.CompletionState);
        Assert.Equal(6, attempts);
        Assert.Equal(6, result.Outputs["Attempts"]);
        Assert.Empty(timers.Canceled);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DeadlineDuringCleanupOrDelayedTimerKeepsTheOriginalFailure(bool cleanup, bool suppress)
    {
        var failure = new IOException();
        var attempts = 0;
        var scope = new RetryWithBackoff
        {
            Body = new ActivityAction { Handler = new Step(() => { attempts++; throw failure; }) },
            BeforeRetry = cleanup ? new ActivityAction { Handler = new Delay { Duration = Pause } } : null,
            InitialDelay = Pause,
            MaxDelay = Pause,
            Deadline = Deadline,
            ContinueOnError = suppress
        };
        // Simulate the deadline callback winning a race with a late timer without sleeping.
        var timers = new ManualTimers();
        var job = new Job(scope, timers);
        await job.RunToIdle();
        var pending = timers[Pause];
        job.Resume(timers[Deadline]);
        var result = await job.Completed;

        Assert.Contains(pending, timers.Canceled);
        Assert.Equal(1, attempts);
        if (suppress)
        {
            Assert.Equal(ActivityInstanceState.Closed, result.CompletionState);
            Assert.Same(failure, result.Outputs["LastException"]);
        }
        else
        {
            Assert.Equal(ActivityInstanceState.Faulted, result.CompletionState);
            Assert.Same(failure, result.TerminationException);
        }
    }

    private sealed class Check(List<string> steps, bool wait) : NativeActivity<bool>
    {
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context)
        {
            steps.Add("condition");
            if (wait) context.CreateBookmark();
            else Result.Set(context, false);
        }
    }
}

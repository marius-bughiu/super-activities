using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Activities.Tests;

public sealed class RetryCancellationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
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
        job.App.Cancel(Limit);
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
        var job = new Job(scope);
        job.App.Extensions.Add(timers);
        await job.RunToIdle();
        int[] delays = [1, 2, 4, 8, 10];
        for (var index = 0; index < delays.Length; index++)
        {
            Assert.Equal(index + 1, attempts);
            Assert.Equal(index + 1, timers.Registered.Count);
            var pending = timers.Registered[TimeSpan.FromSeconds(delays[index])];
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
        var job = new Job(scope);
        job.App.Extensions.Add(timers);
        await job.RunToIdle();
        var pending = timers.Registered[Pause];
        job.Resume(timers.Registered[Deadline]);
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

    private sealed class Job
    {
        private TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<WorkflowApplicationCompletedEventArgs> _completed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<WorkflowApplicationCompletedEventArgs> Completed => _completed.Task.WaitAsync(Limit);
        internal WorkflowApplication App { get; }

        internal Job(RetryWithBackoff scope)
        {
            App = new WorkflowApplication(scope)
            {
                Idle = _ => _idle.TrySetResult(),
                Completed = e =>
                {
                    _idle.TrySetException(e.TerminationException ?? new InvalidOperationException("Job ended before idle."));
                    _completed.TrySetResult(e);
                },
                OnUnhandledException = _ => UnhandledExceptionAction.Terminate,
                Aborted = e =>
                {
                    _idle.TrySetException(e.Reason);
                    _completed.TrySetException(e.Reason);
                }
            };
        }

        internal void Resume(Bookmark bookmark) =>
            Assert.Equal(BookmarkResumptionResult.Success, App.ResumeBookmark(bookmark, null, Limit));

        internal async Task RunToIdle(Bookmark? bookmark = null)
        {
            if (bookmark is null) App.Run(Limit);
            else
            {
                _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Resume(bookmark);
            }
            await _idle.Task.WaitAsync(Limit);
        }
    }

    private sealed class ManualTimers : TimerExtension
    {
        internal Dictionary<TimeSpan, Bookmark> Registered { get; } = [];
        internal List<Bookmark> Canceled { get; } = [];

        protected override void OnRegisterTimer(TimeSpan timeout, Bookmark bookmark) => Registered.Add(timeout, bookmark);
        protected override void OnCancelTimer(Bookmark bookmark) => Canceled.Add(bookmark);
    }

    private sealed class Step(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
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

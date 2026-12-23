using System.Activities;
using Xunit;

namespace Super.Activities.Tests;

public sealed class PollCancellationTests
{
    private readonly List<string> _steps = [];
    private readonly ManualTimers _timers = new();

    [Theory]
    [InlineData("body", 1)]
    [InlineData("value", 2)]
    [InlineData("condition", 3)]
    [InlineData("wait", 3)]
    public async Task StopEndsTheScopeWithoutAnotherCheck(string phase, int steps)
    {
        Phase<T> At<T>(string name) => new(name == phase, () => _steps.Add(name));
        var job = await Stop(new Job(new PollUntil<string>
        {
            Body = new ActivityAction { Handler = At<string>("body") },
            Value = At<string>("value"),
            Condition = At<bool>("condition")
        }, _timers));
        Assert.Equal(ActivityInstanceState.Canceled, job.CompletionState);
        Assert.Null(job.TerminationException);
        Assert.Equal(new[] { "body", "value", "condition" }.Take(steps), _steps);
        Assert.Equal(phase == "wait" ? 1 : 0, _timers.Waits.Count);
        Assert.Equal(_timers.Waits.Count, _timers.Canceled.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopDuringAnOverrunningStepIsNotASuccessOrATimeout(bool fails)
    {
        var job = await StopDuringBody(fails ? new IOException() : null).Completed;
        Assert.Equal(ActivityInstanceState.Canceled, job.CompletionState);
        Assert.Equal(["body"], _steps);
        Assert.Empty(_timers.Waits);
    }

    [Fact]
    public async Task StopDoesNotHideABusinessError()
    {
        var failure = new UiPath.Core.BusinessRuleException();
        // Workflow Foundation aborts a workflow for an error that surfaces during cancellation.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StopDuringBody(failure).Completed);
        Assert.Same(failure, error.InnerException);
        Assert.Empty(_timers.Waits);
    }

    // Requests the stop while the body runs. The workflow handles it before the outcome of the body.
    private Job StopDuringBody(Exception? failure)
    {
        Job job = null!;
        job = new Job(new PollUntil<string>
        {
            Body = new ActivityAction
            {
                Handler = new Step(() =>
                {
                    _steps.Add("body");
                    _timers.Clock.Advance(TimeSpan.FromHours(1));
                    job.App.BeginCancel(job.App.EndCancel, null);
                    if (failure is not null) throw failure;
                })
            },
            Value = new Read<string>(() => { _steps.Add("value"); return ""; }),
            Condition = new Read<bool>(() => false),
            NotReadyOn = "System.Exception"
        }, _timers);
        job.App.Run(Job.Limit);
        return job;
    }

    private static async Task<WorkflowApplicationCompletedEventArgs> Stop(Job job)
    {
        await job.RunToIdle();
        job.App.Cancel(Job.Limit);
        return await job.Completed;
    }

    private sealed class Phase<T>(bool wait, Action run) : NativeActivity<T>
    {
        protected override bool CanInduceIdle => true;

        protected override void Execute(NativeActivityContext context)
        {
            run();
            if (wait) context.CreateBookmark();
        }
    }
}

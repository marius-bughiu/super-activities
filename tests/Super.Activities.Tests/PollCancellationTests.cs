using System.Activities;
using System.Activities.Statements;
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

    public static TheoryData<Exception?, string?> StoppedSteps => new()
    {
        { null, null },
        { new IOException(), null },
        { new IOException(), "System.Exception" },
        { new OperationCanceledException(), null },
        { new OperationCanceledException(), "System.Exception" }
    };

    [Theory]
    [MemberData(nameof(StoppedSteps), DisableDiscoveryEnumeration = true)]
    public async Task StopDuringAnOverrunningStepIsNotASuccessAnErrorOrATimeout(Exception? failure, string? notReadyOn)
    {
        var job = await StopDuringBody(failure, notReadyOn).Completed;
        Assert.Equal(ActivityInstanceState.Canceled, job.CompletionState);
        Assert.Equal(["body", "finally"], _steps);
        Assert.Empty(_timers.Waits);
    }

    public static TheoryData<Exception> NeverHidden => new()
    {
        new UiPath.Core.BusinessRuleException(),
        new AggregateException(new OperationCanceledException(), new UiPath.Core.SpecialCase()),
        new AccessViolationException()
    };

    [Theory]
    [MemberData(nameof(NeverHidden), DisableDiscoveryEnumeration = true)]
    public async Task StopDoesNotHideABusinessOrFatalError(Exception failure)
    {
        // Workflow Foundation aborts a workflow for an error that surfaces during cancellation.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StopDuringBody(failure, "System.Exception").Completed);
        Assert.Same(failure, error.InnerException);
        Assert.Empty(_timers.Waits);
    }

    // Requests the stop while the body runs. The workflow handles it before the outcome of the body.
    private Job StopDuringBody(Exception? failure, string? notReadyOn)
    {
        Job job = null!;
        var step = new Step(() =>
        {
            _steps.Add("body");
            _timers.Clock.Advance(TimeSpan.FromHours(1));
            job.App.BeginCancel(job.App.EndCancel, null);
            if (failure is not null) throw failure;
        });
        var scope = new PollUntil<string>
        {
            Body = new ActivityAction { Handler = new Sequence { Activities = { step } } },
            Value = new Read<string>(() => { _steps.Add("value"); return ""; }),
            Condition = new Read<bool>(() => false),
            NotReadyOn = notReadyOn!
        };
        job = new Job(new TryCatch { Try = scope, Finally = new Step(() => _steps.Add("finally")) }, _timers);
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

using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class DiagnosticLifecycleTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedFirstBindingReportsItsSummaryToTheInitializingRobot(bool host)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)runtime;
        robot.Settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.FailureThreshold] = "asset:Missing"
        });
        var root = new Sequence { Activities = { new SuperInitialize(), new WriteMessage { Message = "continue" } } };
        var invoker = new WorkflowInvoker(root);
        if (host) invoker.UseSuperExtensions(root, [new RecordingExtension()]);
        invoker.Extensions.Add(runtime);
        invoker.Invoke(Timeout);

        Assert.Single(robot.Messages, line => line.Contains("binding=initial status=Failed"));
        var summary = Assert.Single(robot.Messages, line => line.Contains("Super run summary"));
        Assert.Contains("status=Failed", summary);
        Assert.Contains("configurationFailed=True", summary);
    }

    [Fact]
    public void StandaloneDisabledCheckSharesTheNoticeButLeavesAttachEmptyUntilInitialization()
    {
        using var disabled = new DisableTracking();
        var snapshots = new List<SuperStatus>();
        Func<ActivityContext, string> read = context =>
        {
            Assert.True(SuperExtensions.IsDisabled<RecordingExtension>(context));
            snapshots.Add(SuperExtensions.StatusForRun(context));
            return "checked";
        };
        WriteMessage Check() => new() { Message = new InArgument<string>(context => read(context)) };
        var root = new Sequence { Activities = { Check(), Check(), new SuperInitialize(), Check() } };
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(runtime);
        invoker.Invoke(Timeout);

        Assert.Null(snapshots[0].Attach);
        Assert.Null(snapshots[1].Attach);
        Assert.Equal(SuperAttachState.Disabled, snapshots[2].Attach?.State);
        Assert.EndsWith("[SUPER-D018]", Assert.Single(((RecordingExecutorRuntime)runtime).Messages));
    }

    [Fact]
    public async Task DisabledReloadReportsItsOwnProviderBindingBeforeTheBookmarkRuns()
    {
        var store = new MemoryInstanceStore();
        var root = new Sequence { Activities = { new SuperInitialize(), new WaitForSignal() } };
        var first = new WorkflowApplication(root) { InstanceStore = store };
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Idle = _ => idle.TrySetResult();
        first.Aborted = e => idle.TrySetException(e.Reason);
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        first.Unload(Timeout);

        using var disabled = new DisableTracking();
        var second = new WorkflowApplication(root) { InstanceStore = store };
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        second.Extensions.Add(runtime);
        SuperStatus? bookmark = null;
        second.Extensions.Add(new Action<ActivityContext>(context => bookmark = SuperExtensions.StatusForRun(context)));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Unloaded = _ => finished.TrySetResult();
        second.Aborted = e => finished.TrySetException(e.Reason);
        second.Load(first.Id, Timeout);
        var startup = Assert.Single(((RecordingExecutorRuntime)runtime).Messages);
        Assert.Contains("path=Provider binding=reload status=Disabled", startup);
        Assert.EndsWith("[SUPER-D018]", startup);

        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await finished.Task.WaitAsync(Timeout);
        Assert.Equal(SuperAttachState.Disabled, bookmark?.Attach?.State);
        Assert.Equal(SuperAttachPath.Provider, bookmark?.Attach?.Path);
    }

    private sealed class DisableTracking : IDisposable
    {
        private readonly string? _previous = Environment.GetEnvironmentVariable("SUPER_DISABLED");
        internal DisableTracking() => Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        public void Dispose() => Environment.SetEnvironmentVariable("SUPER_DISABLED", _previous);
    }
}

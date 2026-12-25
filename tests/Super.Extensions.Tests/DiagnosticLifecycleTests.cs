using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Runtime.Serialization;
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
    public void DetachedSnapshotRetainsReadOnlyListsAndCountersInADataContractRoundTrip()
    {
        var status = new SuperStatus
        {
            Attach = new(SuperAttachState.Attached) { Path = SuperAttachPath.Host },
            Extensions = Array.AsReadOnly(new[] { "Orders" }),
            DisabledExtensions = Array.AsReadOnly(new[] { "Orders" }),
            ConfigurationSources = Array.AsReadOnly(new[] { "Project" }),
            Sinks = Array.AsReadOnly(new[] { new SuperSinkStatus("Orders", 6, 2, 1, 3) { Truncated = 4 } }),
            Volume = new() { Selections = 6, Filters = 2, Samples = 4, UsedFallback = true }
        };
        var serializer = new DataContractSerializer(typeof(SuperStatus));
        using var buffer = new MemoryStream();
        serializer.WriteObject(buffer, status);
        buffer.Position = 0;
        var copy = Assert.IsType<SuperStatus>(serializer.ReadObject(buffer));
        Assert.Equal(status.Attach, copy.Attach);
        Assert.Equal(status.Sinks.Single(), Assert.Single(copy.Sinks));
        Assert.Equal(1, copy.Sinks[0].Pending);
        Assert.Equal("Orders", Assert.Single(copy.Extensions));
        Assert.Equal("Orders", Assert.Single(copy.DisabledExtensions));
        Assert.Equal("Project", Assert.Single(copy.ConfigurationSources));
        Assert.Equal(6, copy.Volume.Selected);
        Assert.Equal(2, copy.Volume.Filtered);
        Assert.Equal(4, copy.Volume.SampledOut);
        Assert.True(copy.Volume.Fallback);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)copy.Extensions)[0] = "changed");
    }

    [Fact]
    public async Task StatusVariableSurvivesPersistenceAndStaysDistinctFromTheResumedRun()
    {
        var saved = new Variable<SuperStatus>("saved");
        var observed = new List<SuperStatus>();
        var root = new Sequence
        {
            Variables = { saved },
            Activities =
            {
                new SuperInitialize(),
                new GetSuperStatus { Status = new OutArgument<SuperStatus>(saved) },
                new WaitForSignal(),
                new AddToCollection<SuperStatus>
                {
                    Collection = new InArgument<ICollection<SuperStatus>>(_ => observed),
                    Item = new InArgument<SuperStatus>(saved)
                }
            }
        };
        var store = new MemoryInstanceStore();
        var first = new WorkflowApplication(root) { InstanceStore = store };
        first.UseSuperExtensions(root, [new RecordingExtension()]);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Idle = _ => idle.TrySetResult();
        first.Aborted = e => idle.TrySetException(e.Reason);
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        first.Unload(Timeout);

        var second = new WorkflowApplication(root) { InstanceStore = store };
        SuperStatus? resumed = null;
        second.Extensions.Add(new Action<ActivityContext>(context => resumed = SuperExtensions.StatusForRun(context)));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Unloaded = _ => finished.TrySetResult();
        second.Aborted = e => finished.TrySetException(e.Reason);
        second.Load(first.Id, Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await finished.Task.WaitAsync(Timeout);

        var prior = Assert.Single(observed);
        Assert.Equal(SuperAttachPath.Host, prior.Attach?.Path);
        Assert.Equal(typeof(RecordingExtension).FullName, Assert.Single(prior.Extensions));
        Assert.Equal("super-v1", prior.RedactionPolicyId);
        Assert.Equal(SuperAttacher.RuntimeFingerprint(), prior.RuntimeFingerprint);
        Assert.Empty(prior.Sinks);
        Assert.Equal(0, prior.Volume.Selected);
        Assert.Equal(SuperAttachPath.Provider, resumed?.Attach?.Path);
        Assert.Empty(resumed!.Extensions);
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

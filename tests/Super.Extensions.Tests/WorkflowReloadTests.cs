using System.Activities;
using System.Activities.Runtime.DurableInstancing;
using System.Activities.Statements;
using System.Reflection;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class WorkflowReloadTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly MemoryInstanceStore _store = new();
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory();

    public WorkflowReloadTests()
    {
        File.WriteAllText(Path.Combine(_project.FullName, "project.json"),
            """{"dependencies":{"Super.Extensions.Tests":"[1.0.0]"}}""");
    }

    public void Dispose() => _project.Delete(recursive: true);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task UnloadReleasesDiscoveredExtensionsAfterTheStoreWrite(bool useTransaction, bool failLookup)
    {
        var before = new Probe();
        var root = new Sequence { Activities = { new SuperInitialize(), before } };
        if (failLookup) root.Activities.Add(new FailConfiguration());
        root.Activities.Add(new WaitForSignal());
        var app = Create(root, out var robot, typeof(WorkflowProviderTests.Recorder));
        if (failLookup)
        {
            robot.Settings = new DictionarySettingsReader(new()
            {
                [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(WorkflowProviderTests.Recorder).FullName!,
                ["Super.Test.Deferred"] = "asset:Missing"
            });
        }
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        app.Persist(Timeout);
        var recorder = Assert.IsType<WorkflowProviderTests.Recorder>(Assert.Single(before.Snapshot.Extensions!));
        if (failLookup)
        {
            _store.FailNextUnload = true;
            Assert.Throws<InstancePersistenceException>(() => app.Unload(Timeout));
            app.Persist(Timeout);
        }
        Assert.Equal(0, recorder.DisposeCount);

        if (useTransaction)
        {
            using var transaction = new System.Transactions.TransactionScope();
            app.Unload(Timeout);
            Assert.Equal(0, recorder.DisposeCount);
            transaction.Complete();
        }
        else
        {
            await Task.Factory.FromAsync((callback, state) => app.BeginUnload(Timeout, callback, state),
                app.EndUnload, null).WaitAsync(Timeout);
        }
        Assert.Equal(1, recorder.DisposeCount);
    }

    private sealed class FailConfiguration : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
            var settings = SuperExtensions.SettingsForRun(context);
            Assert.Throws<ConfigurationFailure>(() => settings.TryGetValue("Super.Test.Deferred", out string _));
            Assert.Empty(SuperExtensions.ForRun(context));
        }
    }

    [Fact]
    public async Task FailedUnloadKeepsTheOriginalRegistryLiveWhenTheSameApplicationResumes()
    {
        var before = new Probe();
        var after = new Probe();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize(), before, new WaitForSignal(), after, new WriteMessage { DisplayName = "After" }
            }
        };
        var app = Create(root, out var robot, typeof(WorkflowProviderTests.Recorder));
        var finished = WatchCompletion(app);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        app.Persist(Timeout);
        var recorder = Assert.IsType<WorkflowProviderTests.Recorder>(Assert.Single(before.Snapshot.Extensions!));

        // CoreWF delivers the Unloaded tracking record before it asks the store to save.
        _store.FailNextUnload = true;
        Assert.Throws<InstancePersistenceException>(() => app.Unload(Timeout));
        Assert.False(finished.IsCompleted);
        app.Persist(Timeout);
        Assert.Equal(0, recorder.DisposeCount);

        await Resume(app, finished);
        Assert.Same(before.Snapshot.Extensions, after.Snapshot.Extensions);
        Assert.Same(before.Snapshot.Run, after.Snapshot.Run);
        Assert.Single(recorder.Calls, c => c.Activity.Name == "After" && c.State == "Closed");
        Assert.Single(robot.Messages, m => m.Contains("extension inventory"));
        Assert.Equal(1, recorder.DisposeCount);
    }

    [Fact]
    public async Task LoadDoesNotInitializeAnUnreachedProvider()
    {
        var after = new Probe();
        var root = new Sequence
        {
            Activities = { new WaitForSignal(), new SuperInitialize(), after, new WriteMessage { DisplayName = "After" } }
        };
        var id = await Suspend(root);
        Assert.Null(SuperExtensions.GetAttachStatus(id));

        var second = Create(root, out var robot);
        var bookmark = new Snapshot();
        second.Extensions.Add(new Action<ActivityContext>(bookmark.Read));
        var finished = WatchCompletion(second);
        await Task.Factory.FromAsync((callback, state) => second.BeginLoad(id, Timeout, callback, state),
            second.EndLoad, null).WaitAsync(Timeout);
        Assert.Empty(robot.Messages);
        Assert.Null(SuperExtensions.GetAttachStatus(id));
        await Resume(second, finished);

        bookmark.AssertUnbound();
        var extension = Assert.IsType<RecordingExtension>(Assert.Single(after.Snapshot.Extensions!));
        Assert.Contains(extension.Events, e => e.Name == "After" && e.State == "Closed");
        Assert.Single(robot.Messages, m => m.Contains("path=Provider binding=initial"));
        Assert.Equal(SuperAttachState.Attached, SuperExtensions.GetAttachStatus(id)?.State);
    }

    [Theory]
    [InlineData("_instance", "WorkflowInstanceProxy._instance")]
    [InlineData("GetExtension", "WorkflowInstance.GetExtension")]
    [InlineData(null, "WorkflowInstanceProxy._instance")]
    public async Task FailedReloadLookupDoesNotFaultTheWorkflowOrReuseThePreviousRegistry(
        string? missing, string member)
    {
        var before = new Probe();
        var after = new Probe();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize(), before, new WaitForSignal(), after, new WriteMessage { DisplayName = "After" }
            }
        };
        var id = await Suspend(root);
        var original = Assert.IsType<RecordingExtension>(Assert.Single(before.Snapshot.Extensions!));
        Assert.NotNull(before.Snapshot.Run);
        Assert.Equal(SuperAttachState.Attached, SuperExtensions.GetAttachStatus(id)?.State);

        var second = Create(root, out var robot);
        var bookmark = new Snapshot();
        second.Extensions.Add(new Action<ActivityContext>(bookmark.Read));
        var finished = WatchCompletion(second);
        var resolver = LiveExecutionHook.Resolver;
        try
        {
            LiveExecutionHook.Resolver = missing == null
                ? new FaultyResolver(beforeLookup: () => throw new InvalidOperationException("private host detail"))
                : new FaultyResolver(missing);
            second.Load(id, Timeout);
        }
        finally { LiveExecutionHook.Resolver = resolver; }

        var failed = SuperExtensions.GetAttachStatus(id);
        Assert.Equal(SuperAttachState.Failed, failed?.State);
        Assert.Equal(SuperAttachPath.Provider, failed?.Path);
        Assert.Equal(member, failed?.Member);
        Assert.DoesNotContain("private host detail", failed?.Reason);
        await Resume(second, finished);
        Assert.Same(failed, SuperExtensions.GetAttachStatus(id));
        bookmark.AssertUnbound();
        after.Snapshot.AssertUnbound();
        Assert.Empty(original.Events);
        Assert.DoesNotContain(robot.Messages, m => m.Contains("extension inventory"));
    }

    [Fact]
    public async Task AnotherLoadRetriesAnEarlierFailedLookupBeforeTheBookmarkRuns()
    {
        var after = new Probe();
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new WaitForSignal(), after, new WriteMessage { DisplayName = "After" } }
        };
        var id = await Suspend(root);
        var second = Create(root, out _);
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Unloaded = _ => unloaded.TrySetResult();
        second.Aborted = e => unloaded.TrySetException(e.Reason);
        var resolver = LiveExecutionHook.Resolver;
        try
        {
            LiveExecutionHook.Resolver = new FaultyResolver("_instance");
            second.Load(id, Timeout);
        }
        finally { LiveExecutionHook.Resolver = resolver; }
        Assert.Equal(SuperAttachState.Failed, SuperExtensions.GetAttachStatus(id)?.State);
        second.Unload(Timeout);
        await unloaded.Task.WaitAsync(Timeout);

        var third = Create(root, out var robot);
        var finished = WatchCompletion(third);
        await Task.Factory.FromAsync((callback, state) => third.BeginLoad(id, Timeout, callback, state),
            third.EndLoad, null).WaitAsync(Timeout);
        Assert.Equal(SuperAttachState.Attached, SuperExtensions.GetAttachStatus(id)?.State);
        Assert.Single(robot.Messages, m => m.Contains("path=Provider binding=reload"));
        await Resume(third, finished);
        var extension = Assert.IsType<RecordingExtension>(Assert.Single(after.Snapshot.Extensions!));
        Assert.Contains(extension.Events, e => e.Name == "After" && e.State == "Closed");
    }

    [Fact]
    public async Task ASuperInitializeAfterAFailedResumeContinuesTheTrace()
    {
        Probe before = new(), after = new();
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), before, new WaitForSignal(), new SuperInitialize(), after }
        };
        var id = await Suspend(root);
        var second = Create(root, out _);
        var finished = WatchCompletion(second);
        var resolver = LiveExecutionHook.Resolver;
        try
        {
            LiveExecutionHook.Resolver = new FaultyResolver("_instance");
            second.Load(id, Timeout);
        }
        finally { LiveExecutionHook.Resolver = resolver; }
        Assert.Equal(SuperAttachState.Failed, SuperExtensions.GetAttachStatus(id)?.State);
        await Resume(second, finished);
        Assert.Equal(SuperAttachState.Attached, SuperExtensions.GetAttachStatus(id)?.State);
        var (earlier, run) = (before.Snapshot.Run!, after.Snapshot.Run!);
        Assert.Equal((earlier.TraceId, 2, earlier.SegmentId), (run.TraceId, run.Segment, run.PreviousSegmentId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AResumedPartKeepsItsTraceWhateverTheNewHostSupplies(bool variable)
    {
        const string first = "0af7651916cd43dd8448eb211c80319c", second = "11111111111111111111111111111111";
        Probe before = new(), after = new();
        // An input exists only while Super Initialize runs. The saved state has the trace that came from it.
        var initialize = new SuperInitialize { TraceParent = $"00-{first}-b7ad6b7169203331-01" };
        var root = new Sequence { Activities = { initialize, before, new WaitForSignal(), after } };
        var id = await Suspend(root);
        Assert.Equal(first, before.Snapshot.Run!.TraceId);

        var resumed = Create(root, out var robot);
        var job = Guid.NewGuid();
        var identity = JobRuntime.Create(ExecutorFeatureKeys.RunningJobInformation);
        (identity.JobId, identity.ProjectDirectory) = (job, _project.FullName);
        robot.JobInformation = identity.JobInformation;
        var finished = WatchCompletion(resumed);
        try
        {
            if (variable) Environment.SetEnvironmentVariable("TRACEPARENT", $"00-{second}-2222222222222222-01");
            resumed.Load(id, Timeout);
            await Resume(resumed, finished);
        }
        finally { Environment.SetEnvironmentVariable("TRACEPARENT", null); }
        var (earlier, run) = (before.Snapshot.Run!, after.Snapshot.Run!);
        Assert.Equal((first, 2, earlier.SegmentId), (run.TraceId, run.Segment, run.PreviousSegmentId));
        Assert.Equal((1, null), (earlier.Segment, earlier.PreviousSegmentId));
        Assert.NotEqual(earlier.SegmentId, run.SegmentId);
        Assert.Equal("b7ad6b7169203331", run.Trace.Parent?.SpanId);
        // The job span links to a caller that arrives later. It cannot change the trace any more.
        Assert.Equal(variable ? second : null, run.Trace.Late?.TraceId);
        Assert.DoesNotContain(robot.Messages, message => message.Contains("SUPER-D022"));
    }

    private WorkflowApplication Create(Activity root, out RecordingExecutorRuntime robot, Type? extension = null)
    {
        var app = new WorkflowApplication(root) { InstanceStore = _store };
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        robot = (RecordingExecutorRuntime)runtime;
        robot.JobInformation = FakeJobInformation.Create(_project.FullName);
        robot.Settings = new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = (extension ?? typeof(RecordingExtension)).FullName!,
        });
        app.Extensions.Add(runtime);
        return app;
    }

    private async Task<Guid> Suspend(Activity root)
    {
        var first = Create(root, out _);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Idle = _ => idle.TrySetResult();
        first.Unloaded = _ => unloaded.TrySetResult();
        first.Aborted = e =>
        {
            idle.TrySetException(e.Reason);
            unloaded.TrySetException(e.Reason);
        };
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        first.Persist(Timeout);
        first.Unload(Timeout);
        await unloaded.Task.WaitAsync(Timeout);
        return first.Id;
    }

    private static Task<ActivityInstanceState> WatchCompletion(WorkflowApplication app)
    {
        // A final persistence failure can abort the workflow after Completed has fired.
        var finished = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = ActivityInstanceState.Executing;
        app.Completed = e => state = e.CompletionState;
        app.Unloaded = _ => finished.TrySetResult(state);
        app.Aborted = e => finished.TrySetException(e.Reason);
        return finished.Task;
    }

    private static async Task Resume(WorkflowApplication app, Task<ActivityInstanceState> finished)
    {
        Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        Assert.Equal(ActivityInstanceState.Closed, await finished.WaitAsync(Timeout));
    }

    private sealed class Probe : CodeActivity
    {
        internal Snapshot Snapshot { get; } = new();
        protected override void Execute(CodeActivityContext context) => Snapshot.Read(context);
    }

    private sealed class Snapshot
    {
        internal IReadOnlyList<IActivityExtension>? Extensions { get; private set; }
        internal RunContext? Run { get; private set; }

        internal void Read(ActivityContext context)
        {
            Extensions = SuperExtensions.ForRun(context);
            Run = SuperExtensions.ContextForRun(context);
        }

        internal void AssertUnbound()
        {
            Assert.NotNull(Extensions);
            Assert.Empty(Extensions);
            Assert.Null(Run);
        }
    }
}

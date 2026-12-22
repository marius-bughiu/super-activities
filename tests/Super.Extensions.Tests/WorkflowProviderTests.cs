using System.Activities;
using System.Activities.Hosting;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using Super.Extensions.Tests;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

[assembly: Super.Extensions.SuperExtension(typeof(WorkflowProviderTests.Recorder))]

namespace Super.Extensions.Tests;

public sealed class WorkflowProviderTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory();
    private readonly IExecutorRuntime _runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    private RecordingExecutorRuntime Robot => (RecordingExecutorRuntime)_runtime;

    public WorkflowProviderTests()
    {
        File.WriteAllText(Path.Combine(_project.FullName, "project.json"),
            """{"dependencies":{"Super.Extensions.Tests":"[1.0.0]"}}""");
        Robot.JobInformation = FakeJobInformation.Create(_project.FullName);
        Robot.Settings = new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(Recorder).FullName!,
        });
    }

    public void Dispose() => _project.Delete(recursive: true);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DiscoveryReceivesEveryActivityOnceFromRootEntry(bool instanceOnlyHost, bool lateInitialization)
    {
        var probe = new Probe { DisplayName = "Check" };
        var root = Workflow(probe);
        if (lateInitialization)
            root.Activities.Insert(0, new WriteMessage { DisplayName = "Early", Message = "Before discovery" });
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        var host = new InstanceObserver();
        if (instanceOnlyHost) invoker.Extensions.Add(host);
        invoker.Invoke(TimeSpan.FromSeconds(10));

        var recorder = Assert.IsType<Recorder>(Assert.Single(probe.Extensions));
        CheckEvents(root, probe, recorder);
        // Even records flushed before discovery must use the bound job and settings.
        Assert.All(recorder.Calls, call =>
        {
            Assert.Same(probe.Run, call.Run);
            Assert.Equal(_project.FullName, call.Run.ProjectDirectory);
            Assert.Equal("Orders", call.Run.FolderName);
            Assert.Empty(call.Arguments);
        });
        Assert.IsAssignableFrom<IWorkflowInstanceExtension>(probe.Dispatcher);
        Assert.Equal(1, recorder.DisposeCount);
        Assert.Single(Robot.Messages, m => m.Contains("extension inventory") && m.Contains(typeof(Recorder).FullName!));
        Assert.Single(Robot.Messages, m => m.Contains("path=Provider"));
        if (instanceOnlyHost)
        {
            Assert.NotEmpty(host.Records);
            Assert.All(host.Records, record => Assert.IsAssignableFrom<WorkflowInstanceRecord>(record));
        }
    }

    [Fact]
    public void SkippedInitializationLeavesTheProviderUnbound()
    {
        var probe = new Probe();
        var root = new Sequence
        {
            Activities = { new If { Condition = false, Then = new SuperInitialize() }, probe }
        };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke(TimeSpan.FromSeconds(10));

        Assert.IsAssignableFrom<IWorkflowInstanceExtension>(probe.Dispatcher);
        Assert.Empty(probe.Extensions);
        Assert.Null(probe.Run);
        Assert.Null(SuperExtensions.GetAttachStatus(probe.IdAtExecution));
        Assert.Empty(Robot.Messages);
    }

    [Fact]
    public void NormalProviderPathDoesNotReadPrivateExecutorFields()
    {
        var probe = new Probe();
        var root = Workflow(probe);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        var resolver = LiveExecutionHook.Resolver;
        var reads = 0;
        try
        {
            LiveExecutionHook.Resolver = new FaultyResolver("_executor", beforeLookup: () => Interlocked.Increment(ref reads));
            invoker.Invoke(TimeSpan.FromSeconds(10));
        }
        finally { LiveExecutionHook.Resolver = resolver; }

        Assert.Equal(0, reads);
        CheckEvents(root, probe, Assert.IsType<Recorder>(Assert.Single(probe.Extensions)));
        Assert.Single(Robot.Messages, m => m.Contains("path=Provider"));
    }

    [Fact]
    public void FailedProviderCheckUsesOneReflectionDispatcherForTheRemainingActivities()
    {
        var probe = new Probe();
        var root = Workflow(probe);
        root.Activities.Insert(0, new StopProvider());
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke(TimeSpan.FromSeconds(10));

        var recorder = Assert.IsType<Recorder>(Assert.Single(probe.Extensions));
        Assert.Equal(new[] { "Executing", "Closed" }, recorder.Calls
            .Where(c => c.Activity.Id == probe.Id).Select(c => c.State));
        Assert.Single(recorder.Calls, c => c.IsRoot && c.State == "Closed");
        Assert.Equal(1, recorder.DisposeCount);
        var status = SuperExtensions.GetAttachStatus(probe.IdAtExecution);
        Assert.Equal(SuperAttachState.Attached, status?.State);
        Assert.Equal(SuperAttachPath.Reflection, status?.Path);
        Assert.Single(Robot.Entries, entry => entry.Level == TraceEventType.Information &&
            entry.Message.Contains("path=Reflection"));
        Assert.DoesNotContain(Robot.Messages, m => m.Contains("path=Provider"));
    }

    [Fact]
    public void OverflowRetainsTheEarliestRecordsWarnsOnceAndDeliversAfterBinding()
    {
        const int capacity = ExtensionDispatchTrackingParticipant.BufferCapacity;
        var probe = new Probe { DisplayName = "After binding" };
        var root = new Sequence { DisplayName = "Main" };
        // Empty sequences have no argument expressions that might consume a buffer slot.
        var early = Enumerable.Range(0, capacity * 2 + 1)
            .Select(i => new Sequence { DisplayName = $"Early {i}" }).ToArray();
        foreach (var child in early) root.Activities.Add(child);
        root.Activities.Add(new SuperInitialize());
        root.Activities.Add(probe);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke(TimeSpan.FromSeconds(15));

        var calls = Assert.IsType<Recorder>(Assert.Single(probe.Extensions)).Calls;
        var expected = early.SelectMany(activity => new[] { (activity.Id, "Executing"), (activity.Id, "Closed") })
            .Prepend((root.Id, "Executing")).Take(capacity);
        Assert.Equal(expected, calls.Where(c => c.Activity.TypeName == typeof(Sequence).FullName &&
            !(c.IsRoot && c.State == "Closed")).Select(c => (c.Activity.Id, c.State)));
        Assert.Equal(new[] { "Executing", "Closed" }, calls.Where(c => c.Activity.Id == probe.Id).Select(c => c.State));
        Assert.Equal((root.Id, "Closed"), (calls[^1].Activity.Id, calls[^1].State));
        var warning = Assert.Single(Robot.Entries, entry => entry.Level == TraceEventType.Warning);
        Assert.Contains("pre-binding buffer", warning.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HostDispatcherSupersedesDefaultProviderWithoutDuplicateCallbacks()
    {
        var recorder = new Recorder();
        var probe = new Probe { DisplayName = "Check" };
        var root = Workflow(probe);
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder]);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke(TimeSpan.FromSeconds(10));

        Assert.Same(recorder, Assert.Single(probe.Extensions));
        CheckEvents(root, probe, recorder, SuperAttachPath.Host);
        Assert.Equal(0, recorder.DisposeCount);
        Assert.Single(Robot.Messages, m => m.Contains("path=Host"));
        Assert.DoesNotContain(Robot.Messages, m => m.Contains("path=Provider"));
    }

    [Fact]
    public void ReusingAWorkflowDefinitionCreatesFreshProvidersAndRegistries()
    {
        var probe = new Probe();
        var root = Workflow(probe);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke(TimeSpan.FromSeconds(10));
        var first = Assert.IsType<Recorder>(Assert.Single(probe.Extensions));
        var firstDispatcher = Assert.IsType<ExtensionDispatchTrackingParticipant>(probe.Dispatcher);
        var firstId = probe.IdAtExecution;
        CheckEvents(root, probe, first);

        invoker.Invoke(TimeSpan.FromSeconds(10));
        var second = Assert.IsType<Recorder>(Assert.Single(probe.Extensions));
        Assert.NotSame(first, second);
        Assert.NotSame(firstDispatcher, Assert.IsType<ExtensionDispatchTrackingParticipant>(probe.Dispatcher));
        Assert.NotEqual(firstId, probe.IdAtExecution);
        CheckEvents(root, probe, second);
        Assert.All(first.Calls, call => Assert.Equal(firstId, call.WorkflowInstanceId));
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
    }

    private static Sequence Workflow(Probe probe) => new()
    {
        DisplayName = "Main",
        Activities =
        {
            new SuperInitialize { DisplayName = "First", FolderName = "Orders" },
            new SuperInitialize { DisplayName = "Again", FolderName = "Ignored" },
            probe
        }
    };

    private static void CheckEvents(Sequence root, Probe probe, Recorder recorder,
        SuperAttachPath path = SuperAttachPath.Provider)
    {
        var expected = new List<(string, string, bool)> { (root.Id, "Executing", true) };
        foreach (var activity in root.Activities)
        {
            expected.Add((activity.Id, "Executing", false));
            expected.Add((activity.Id, "Closed", false));
        }
        expected.Add((root.Id, "Closed", true));
        Assert.Equal(expected, recorder.Calls.Select(c => (c.Activity.Id, c.State, c.IsRoot)));
        Assert.All(recorder.Calls, call => Assert.Equal(probe.IdAtExecution, call.WorkflowInstanceId));
        var status = SuperExtensions.GetAttachStatus(probe.IdAtExecution);
        Assert.Equal(SuperAttachState.Attached, status?.State);
        Assert.Equal(path, status?.Path);
    }

    // Simulate an unusable provider after WF has instantiated it, before Super Initialize runs.
    private sealed class StopProvider : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
            => context.GetExtension<ExtensionDispatchTrackingParticipant>().Stop();
    }

    private sealed class Probe : CodeActivity
    {
        internal IReadOnlyList<IActivityExtension> Extensions { get; private set; } = [];
        internal ExtensionDispatchTrackingParticipant? Dispatcher { get; private set; }
        internal RunContext? Run { get; private set; }
        internal Guid IdAtExecution { get; private set; }

        protected override void Execute(CodeActivityContext context)
        {
            IdAtExecution = context.WorkflowInstanceId;
            Dispatcher = context.GetExtension<ExtensionDispatchTrackingParticipant>();
            Extensions = SuperExtensions.ForRun(context);
            Run = SuperExtensions.ContextForRun(context);
        }
    }

    public sealed class Recorder : IActivityExtension, IDisposable
    {
        internal List<ExtensionExecutionContext> Calls { get; } = [];
        internal int DisposeCount { get; private set; }
        public string Name => nameof(Recorder);
        public bool AppliesTo(Activity activity) => activity is Sequence or SuperInitialize or Probe or WriteMessage;
        public void OnBeforeExecute(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnAfterExecute(ExtensionExecutionContext context) => Calls.Add(context);
        public void Dispose() => DisposeCount++;
    }

    private sealed class InstanceObserver : TrackingParticipant
    {
        internal List<TrackingRecord> Records { get; } = [];

        internal InstanceObserver() => TrackingProfile = new TrackingProfile
        {
            Queries = { new WorkflowInstanceQuery { States = { "*" } } }
        };

        protected override void Track(TrackingRecord record, TimeSpan timeout) => Records.Add(record);
    }
}

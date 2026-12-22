using System.Activities;
using System.Activities.Runtime.DurableInstancing;
using System.Activities.Statements;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class ActivityVolumeLifecycleTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private const string Policy = SuperExtensionsSettingKeys.VolumePolicy;
    private const string Lookup = "Example.Lookup";

    [Fact]
    public void RebindingDiscardsEarlierPayloadsAndRetainsTheHostVolumePolicy()
    {
        var root = new Sequence
        {
            Activities =
            {
                Work("old"), new SuperInitialize(), Work("current"), Work("over limit")
            }
        };
        using var probe = new Producer();
        var settings = new DictionarySettingsReader(new() { [Policy] = """{"perJob":1}""" });
        new WorkflowInvoker(root).UseSuperExtensions(root, [probe], projectSettings: settings).Invoke(Timeout);

        Assert.Equal(3, probe.Offered.Count);
        Assert.Equal("current", Assert.Single(probe.Sink.Events).Name);
        var stats = probe.Offered[0].Run.Volume;
        Assert.Same(stats, probe.Offered[^1].Run.Volume);
        Assert.Equal(1, stats.Discarded);
        Assert.Equal(1, stats.Limited);
        Assert.Equal(1, stats.Selected);
    }

    [Fact]
    public void RebindingKeepsTheBudgetSpentOnImmediateDeliveries()
    {
        var root = new Sequence { Activities = { Work("first"), new SuperInitialize(), Work("second") } };
        using var probe = new Producer();
        var settings = new DictionarySettingsReader(new() { [Policy] = """{"perJob":1,"successPercent":100}""" });
        new WorkflowInvoker(root).UseSuperExtensions(root, [probe], projectSettings: settings).Invoke(Timeout);
        Assert.Equal("first", Assert.Single(probe.Sink.Events).Name);
        Assert.Equal(1, probe.CompletedSelection);
        Assert.Equal(1, probe.Offered[^1].Run.Volume.Limited);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfigurationFailureCannotReleaseAnEarlierTail(bool retry)
    {
        var host = JobRuntime.Create(ExecutorFeatureKeys.Settings);
        host.Settings = new DictionarySettingsReader(new() { [Lookup] = "asset:Missing" });
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), Work("before"), new ReadFailure(), Work("during") }
        };
        if (retry)
        {
            var values = new Dictionary<string, string> { ["Missing"] = "bound" };
            root.Activities.Add(new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => values) });
            root.Activities.Add(Work("after"));
        }
        using var probe = new Producer();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [probe]);
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke(Timeout);
        Assert.Equal(retry ? 2 : 1, probe.Offered.Count);
        Assert.Equal(1, probe.Offered[0].Run.Volume.Discarded);
        Assert.Equal(retry ? 1 : 0, probe.Flushes);
        Assert.Equal(retry ? new[] { "after" } : [], probe.Sink.Events.Select(e => e.Name));
    }

    [Fact]
    public void OnlyPreparedSnapshotsSurviveAndAThrowingFlushDoesNotSkipOtherExtensions()
    {
        var root = new Sequence { Activities = { Work("order") } };
        using var broken = new Producer { ThrowOnFlush = true };
        using var healthy = new Producer();
        var settings = new DictionarySettingsReader(new()
        {
            [Policy] = """{"defaultLevel":"Span"}""",
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"check","patterns":["private order"]}"""
        });
        new WorkflowInvoker(root).UseSuperExtensions(root, [broken, healthy], captureArguments: true,
            projectSettings: settings).Invoke(Timeout);

        Assert.Equal(1, broken.Flushes);
        Assert.Equal(1, healthy.Flushes);
        Assert.Equal(1, healthy.CompletedSelection);
        var submitted = Assert.Single(healthy.Offered);
        Assert.Empty(submitted.Arguments);
        var item = Assert.Single(healthy.Sink.Events);
        Assert.Equal("[redacted]", item.Properties["Details"]);
        Assert.False(item.Properties.ContainsKey("Password"));
        Assert.Equal(0, healthy.AcceptedDuringCallback);
        int outside = 0;
        submitted.FlushOnCompletion(() => outside++);
        Assert.Equal(1, outside);
        Assert.Throws<ArgumentNullException>(() => submitted.FlushOnCompletion(null!));
    }

    [Fact]
    public void DelayedQueueRejectionsCountPerDestinationAndWarnOnce()
    {
        var host = JobRuntime.Create(ExecutorFeatureKeys.LogMessage);
        using var closed = new Producer { CloseAfterTwo = true };
        using var healthy = new Producer();
        var root = new Sequence { Activities = { new SuperInitialize(), Work("one"), Work("two") } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [closed, healthy]);
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke(Timeout);

        Assert.Equal(2, closed.CompletedSelection);
        Assert.Equal(2, closed.Pipeline.DroppedCount);
        Assert.Empty(closed.Sink.Events);
        Assert.Equal(["one", "two"], healthy.Sink.Events.Select(e => e.Name));
        Assert.Single(host.Messages, message => message.Contains("full or closed sink queue"));
    }

    [Fact]
    public async Task PersistedPrefixIsNotReplayedAfterAnUnsuccessfulUnload()
    {
        var store = new MemoryInstanceStore();
        var root = new Sequence { Activities = { Work("before"), new WaitForSignal(), Work("after") } };
        using var probe = new Producer();
        var settings = new DictionarySettingsReader(new() { [Policy] = """{"slowest":0,"slowRunMs":0}""" });
        var app = new WorkflowApplication(root) { InstanceStore = store }
            .UseSuperExtensions(root, [probe], projectSettings: settings);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => completed.TrySetResult();
        app.Aborted = e => completed.TrySetException(e.Reason);
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        Assert.Equal(0, probe.Pipeline.AcceptedCount);
        app.Persist(Timeout);
        Assert.Equal(1, probe.Pipeline.AcceptedCount);
        store.FailNextUnload = true;
        Assert.Throws<InstancePersistenceException>(() => app.Unload(Timeout));
        Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await completed.Task.WaitAsync(Timeout);

        Assert.Equal("before", Assert.Single(probe.Sink.Events).Name);
        var stats = probe.Offered[0].Run.Volume;
        Assert.Equal(1, stats.PartialFlushes);
        Assert.Equal(1, stats.Selected);
        Assert.Equal(1, stats.SampledOut);
        Assert.Equal(1, probe.Flushes);
    }

    private static WriteMessage Work(string name) => new() { DisplayName = name, Message = "hello" };

    private sealed class ReadFailure : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => Assert.Throws<ConfigurationFailure>(() =>
            SuperExtensions.SettingsForRun(context).TryGetValue(Lookup, out string _));
    }

    private sealed class Producer : IWorkflowEventExtension, IDisposable
    {
        public readonly Destination Sink = new();
        public readonly List<ExtensionExecutionContext> Offered = [];
        public string Name => ThrowOnFlush ? "broken" : CloseAfterTwo ? "closed" : "producer";
        public bool CloseAfterTwo { get; init; }
        public bool ThrowOnFlush { get; init; }
        public SinkPipeline Pipeline { get; }
        public long AcceptedDuringCallback { get; private set; }
        public int Flushes { get; private set; }
        public long CompletedSelection { get; private set; } = -1;
        public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle;
        public Producer() => Pipeline = new SinkPipeline(Sink);
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Offered.Add(context);
            Pipeline.TryEnqueue(new(context.Activity.Name, new Dictionary<string, string>
            {
                ["Details"] = "private order", ["Password"] = "omit"
            }, context.EventTime));
            AcceptedDuringCallback = Pipeline.AcceptedCount;
            if (CloseAfterTwo && Offered.Count == 2) Pipeline.Dispose();
            context.FlushOnCompletion(() => Flushes += 10);
            context.FlushOnCompletion(Flush);
        }
        private void Flush()
        {
            Flushes++;
            if (ThrowOnFlush) throw new InvalidOperationException("Failed flush");
            Pipeline.Flush();
        }
        public void OnRunCompleted(RunCompletedEvent context) => CompletedSelection = context.Run.Volume.Selected;
        public void Dispose() => Pipeline.Dispose();
    }

    private sealed class Destination : ISink
    {
        public readonly List<SinkEvent> Events = [];
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            Events.AddRange(batch);
            return ValueTask.CompletedTask;
        }
    }
}

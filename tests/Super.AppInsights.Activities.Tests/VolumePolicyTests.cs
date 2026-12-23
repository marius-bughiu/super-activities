using System.Activities;
using System.Activities.Statements;
using System.Globalization;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using Leaf = Super.AppInsights.Activities.Tests.SafeTelemetryTests.AddToDictionaryProbe;

namespace Super.AppInsights.Activities.Tests;

public sealed class VolumePolicyTests
{
    [Fact]
    public void DefaultLoopExportsTenSlowestLeavesAndRootWithoutFilteringCallbacks()
    {
        var root = new ForEach<int>
        {
            DisplayName = "Loop",
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(1, 1000)),
            Body = new ActivityAction<int>
            {
                Handler = new Sequence { DisplayName = "Iteration", Activities = { new Leaf { DisplayName = "Work" } } }
            }
        };
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var callbacks = new Completions();
        new WorkflowInvoker(root).UseSuperExtensions(root, [client, callbacks]).Invoke(WorkflowTestHost.Timeout);

        // The unfiltered completion stream is the baseline. A loop reuses its definition IDs.
        Assert.Equal(2001, callbacks.Records.Count);
        Assert.Equal(11, sink.Sent.Count);
        Assert.Equal("Loop", sink.Sent[^1].Properties["ActivityName"]);
        Assert.All(sink.Sent.Take(10), item => Assert.Equal("Work", item.Properties["ActivityName"]));
        var exported = sink.Sent.Select(item => item.Properties["ActivityInstanceId"]).ToArray();
        Assert.Distinct(exported);
        Assert.Equal(callbacks.Records.Select(item => item.InstanceId).Where(id => exported.Contains(id)), exported);
        // Compare durations as a set so ties on a coarse clock can select either instance.
        var slowest = callbacks.Records.Where(item => item.Name == "Work")
            .Select(item => item.Duration!.Value.TotalMilliseconds).OrderDescending().Take(10);
        Assert.Equal(slowest, sink.Sent.Take(10)
            .Select(item => double.Parse(item.Properties["DurationMs"], CultureInfo.InvariantCulture))
            .OrderDescending());
    }

    [Fact]
    public void ExplicitEventsFromATerminalCallbackAndItsChildDoNotUseTheOuterSampler()
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var outer = new Sequence();
        var nested = new Nested(client);
        var settings = Policy("""{"defaultLevel":"Off"}""");
        new WorkflowInvoker(outer).UseSuperExtensions(outer, [client, nested], projectSettings: settings)
            .Invoke(WorkflowTestHost.Timeout);
        Assert.Equal(new[] { "Manual", "Child" }, sink.Sent.Select(item => item.Name));
        Assert.Equal(0, nested.Run!.Volume.Filtered);
    }

    private sealed class Nested(AppInsightsActivityExtension client) : IActivityExtension
    {
        public string Name => "Nested";
        public RunContext? Run;
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Run = context.Run;
            client.TrackCustomEvent("Manual", null);
            var child = new TrackEvent { EventName = "Child" };
            new WorkflowInvoker(child).UseSuperExtensions(child, [client]).Invoke(WorkflowTestHost.Timeout);
        }
    }

    [Fact]
    public void KeepAllPreservesNestedCompletionsInDeliveryOrder()
    {
        var root = new Sequence
        {
            DisplayName = "Root",
            Activities =
            {
                new Leaf { DisplayName = "First" },
                new Sequence { DisplayName = "Nested", Activities = { new Leaf { DisplayName = "Last" } } }
            }
        };
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        new WorkflowInvoker(root).UseSuperExtensions(root, [client],
            projectSettings: Policy("""{"successPercent":100,"exclude":[]}""")).Invoke(WorkflowTestHost.Timeout);

        Assert.Equal(new[] { "First", "Last", "Nested", "Root" },
            sink.Sent.Select(item => item.Properties["ActivityName"]));
    }

    [Fact]
    public void FaultKeepsEarlierCompletionsAtZeroPercentSuccessSampling()
    {
        var root = Steps();
        root.Activities.Add(new Throw
        {
            DisplayName = "Fail",
            Exception = new InArgument<Exception>(_ => new InvalidOperationException("Order rejected"))
        });
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var callbacks = new Completions();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [client, callbacks],
            projectSettings: Policy("""{"successPercent":0,"exclude":[]}"""));
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(WorkflowTestHost.Timeout));

        Assert.Contains(sink.Sent, item =>
            item.Properties["ActivityName"] == "Fail" && item.Properties["State"] == "Faulted");
        Assert.Equal(16, callbacks.Records.Count(item => item.Name.StartsWith("Step ")));
        Assert.Equal(callbacks.Records.Select(item => item.InstanceId),
            sink.Sent.Select(item => item.Properties["ActivityInstanceId"]));
    }

    [Fact]
    public void OneFaultedTailFitsTheDefaultQueueEvenWithABusyWorker()
    {
        var root = new Sequence
        {
            Activities =
            {
                new ForEach<int>
                {
                    Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(1, 1000)),
                    Body = new ActivityAction<int> { Handler = new Leaf() }
                },
                new Throw { Exception = new InArgument<Exception>(_ => new InvalidOperationException("Rejected")) }
            }
        };
        int started = 0;
        using var sink = new RecordingSink
        {
            OnSend = () =>
            {
                if (Interlocked.Exchange(ref started, 1) == 0) Thread.Sleep(100);
            }
        };
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var callbacks = new Completions();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [client, callbacks]);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(WorkflowTestHost.Timeout));
        Assert.Equal(0, client.DroppedEventCount);
        Assert.True(callbacks.Records.Count >= 1002);
        Assert.Equal(callbacks.Records.Select(item => item.InstanceId),
            sink.Sent.Select(item => item.Properties["ActivityInstanceId"]));
    }

    [Fact]
    public void SlowSuccessKeepsEarlierCompletionsEvenWithNoSlowestSlots()
    {
        var root = Steps();
        root.Activities.Add(new Delay { Duration = TimeSpan.FromMilliseconds(50) });
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        new WorkflowInvoker(root).UseSuperExtensions(root, [client],
            projectSettings: Policy("""{"successPercent":0,"slowRunMs":1,"slowest":0}"""))
            .Invoke(WorkflowTestHost.Timeout);

        Assert.Equal(root.Activities.Select(item => item.Id).Append(root.Id),
            sink.Sent.Select(item => item.Properties["ActivityId"]));
    }

    [Fact]
    public async Task PartialFlushReachesTheSinkBeforeRootCompletionWithoutRepeatingThePrefix()
    {
        var root = new Sequence
        {
            Activities =
            {
                new Leaf { DisplayName = "First" },
                new Delay { Duration = TimeSpan.FromMilliseconds(50) },
                new WaitForSignal()
            }
        };
        var timeout = WorkflowTestHost.Timeout;
        var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sink = new RecordingSink { OnFlush = () => flushed.TrySetResult() };
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [client],
            projectSettings: Policy("""{"slowRunMs":0,"slowest":0,"flushIntervalMs":1}"""));
        app.Idle = e =>
        {
            if (e.Bookmarks.Any(b => b.BookmarkName == WaitForSignal.BookmarkName)) waiting.TrySetResult();
        };
        app.Completed = e =>
        {
            if (e.CompletionState == ActivityInstanceState.Closed) completed.TrySetResult();
            else completed.TrySetException(e.TerminationException ?? new InvalidOperationException());
        };
        app.Aborted = e => completed.TrySetException(e.Reason);
        app.Run(timeout);

        await Task.WhenAll(waiting.Task, flushed.Task).WaitAsync(timeout);
        Assert.False(completed.Task.IsCompleted);
        Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(WaitForSignal.BookmarkName, null, timeout));
        await completed.Task.WaitAsync(timeout);
        Assert.Single(sink.Sent, item => item.Properties["ActivityName"] == "First");
        Assert.Equal(root.Id, sink.Sent[^1].Properties["ActivityId"]);
        Assert.Distinct(sink.Sent.Select(item => item.Properties["ActivityInstanceId"]));
    }

    private static Sequence Steps()
    {
        var root = new Sequence { DisplayName = "Root" };
        for (int i = 0; i < 16; i++) root.Activities.Add(new Leaf { DisplayName = $"Step {i}" });
        return root;
    }

    private static Settings Policy(string json) => new(new() { [SuperExtensionsSettingKeys.VolumePolicy] = json });

    private sealed class Completions : IActivityExtension
    {
        public string Name => "Completion counter";
        public bool AppliesTo(Activity activity) => true;
        public List<(string InstanceId, string Name, TimeSpan? Duration)> Records { get; } = new();
        public void OnActivityClosed(ExtensionExecutionContext context) =>
            Records.Add((context.Activity.InstanceId, context.Activity.Name, context.Duration));
    }
}

using System.Activities;
using System.Activities.Statements;
using System.Runtime.CompilerServices;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SinkDiagnosticsTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("")]
    [InlineData("2.Orders")]
    [InlineData("Orders\nSuccess")]
    [InlineData("Orders@contoso")]
    [InlineData("Orders01234567890123456789012345678901234567890123456789012345678")]
    public void InvalidLabelIsRejectedBeforeRegistration(string label)
    {
        var run = new RunConfiguration();
        using var scope = new RuntimeScope(null, run);
        Assert.Throws<ArgumentException>(() => new SinkPipeline(new Destination(), new() { DiagnosticName = label }));
        Assert.Empty(run.Health.Sinks.Snapshot());
    }

    [Fact]
    public void ActivationRegistersIdleSinksAndEqualLabelsShareCountsAcrossBindings()
    {
        using var state = new RunConfigurationState();
        using var scope = new RuntimeScope(null, new RunConfiguration(state: state));
        using var idle = new SinkPipeline(new Destination());
        const string label = "Audit.Orders-v1_primary";
        var options = new SinkOptions { DiagnosticName = label };
        using var first = new SinkPipeline(new Destination(), options);
        using var second = new SinkPipeline(new Destination(), options);
        var before = state.Health.Sinks.Snapshot();
        Assert.Equal([label, nameof(Destination)], before.Select(s => s.Name));
        Assert.Throws<NotSupportedException>(() => ((IList<SuperSinkStatus>)before).Clear());
        Assert.Equal(SinkDrainResult.Drained, first.EnqueueAndFlush(new("order")));
        using (new RuntimeScope(null, new RunConfiguration(state: state)))
            Assert.Equal(SinkDrainResult.Drained, second.EnqueueAndFlush(new("payment")));

        Assert.All(before, status => Assert.Equal(0, status.Accepted));
        var after = state.Health.Sinks.Snapshot();
        Assert.Equal(new SuperSinkStatus(label, 2, 2, 0, 0), after[0]);
        Assert.Equal(before[1], after[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedBatchCountsEachSubmissionExactlyOnceAfterRetries(bool succeeds)
    {
        var left = new RunConfiguration();
        var right = new RunConfiguration();
        var item = new SinkEvent("step");
        var batches = new List<IReadOnlyList<SinkEvent>>();
        using var pipeline = new SinkPipeline(new Destination(batch =>
        {
            batches.Add(batch);
            return succeeds && batches.Count == 2 ? ValueTask.CompletedTask : ValueTask.FromException(new IOException());
        }), new() { MaxRetries = 1, RetryDelay = TimeSpan.FromMilliseconds(1), BatchDelay = TimeSpan.FromSeconds(30) });
        using (new RuntimeScope(null, left)) Assert.True(pipeline.TryEnqueue(item));
        using (new RuntimeScope(null, right)) Assert.True(pipeline.TryEnqueueExplicit(item));
        Assert.True(pipeline.TryEnqueue(item)); // No workflow owns the third copy.
        Assert.True(pipeline.Flush());
        Assert.Equal(2, batches.Count);
        Assert.Same(batches[0], batches[1]);
        Assert.Equal(3, batches[0].Count);
        Assert.All(batches[0], sent => Assert.Same(item, sent));
        foreach (var run in new[] { left, right })
        {
            var status = Assert.Single(run.Health.Sinks.Snapshot());
            Assert.Equal(new SuperSinkStatus(nameof(Destination), 1, succeeds ? 1 : 0, 0, succeeds ? 0 : 1), status);
            Assert.Equal(0, status.Pending);
        }
    }

    [Fact]
    public void EachRunCountsItsOwnEventsOfASharedBatchThatArrivedInPart()
    {
        var left = new RunConfiguration();
        var right = new RunConfiguration();
        using var pipeline = new SinkPipeline(new Partial(1, 2, 4), new() { BatchDelay = TimeSpan.FromSeconds(30) });
        foreach (var run in new[] { left, left, right, left, right, right, right })
            using (new RuntimeScope(null, run)) Assert.True(pipeline.TryEnqueue(new("step")));
        Assert.True(pipeline.Flush());
        Assert.Equal((4L, 3L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Equal(new SuperSinkStatus(nameof(Partial), 3, 2, 0, 1), Assert.Single(left.Health.Sinks.Snapshot()));
        Assert.Equal(new SuperSinkStatus(nameof(Partial), 4, 2, 0, 2), Assert.Single(right.Health.Sinks.Snapshot()));
    }

    private sealed class Partial(params int[] missing) : IConfirmingSink
    {
        public void Hurry(long until) { }

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<Task<IReadOnlySet<int>>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken token) =>
            new(Task.FromResult<IReadOnlySet<int>>(missing.ToHashSet()));
    }

    [Fact]
    public void ShortenedFieldsBelongToTheRunOfTheirEvent()
    {
        var left = new RunConfiguration();
        var right = new RunConfiguration();
        SinkPipeline? sink = null;
        using var pipeline = sink = new SinkPipeline(new Destination(batch =>
        {
            for (int i = 0; i < batch.Count; i++) sink!.CountTruncated(i, i + 1);
            return ValueTask.CompletedTask;
        }), new() { BatchDelay = TimeSpan.FromSeconds(30) });
        using (new RuntimeScope(null, left)) Assert.True(pipeline.TryEnqueue(new("first")));
        using (new RuntimeScope(null, right)) Assert.True(pipeline.TryEnqueue(new("second")));
        Assert.True(pipeline.TryEnqueue(new("no run")));
        Assert.True(pipeline.Flush());
        Assert.Equal(1, Assert.Single(left.Health.Sinks.Snapshot()).Truncated);
        Assert.Equal(2, Assert.Single(right.Health.Sinks.Snapshot()).Truncated);
        pipeline.CountTruncated(0, 5); // The batch is over.
        Assert.Equal(1, Assert.Single(left.Health.Sinks.Snapshot()).Truncated);
    }

    [Fact]
    public async Task DropsAndPendingBelongToTheirProducersEvenWhenAnotherJobsBatchIsBlocked()
    {
        var left = new RunConfiguration();
        var right = new RunConfiguration(inputs: new() { [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"drop"}""" });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pipeline = new SinkPipeline(new Destination(batch =>
        {
            entered.TrySetResult();
            return new ValueTask(release.Task.WaitAsync(Guard));
        }), new() { Capacity = 1 });
        try
        {
            using (new RuntimeScope(null, left)) Assert.True(pipeline.TryEnqueue(new("in flight")));
            await entered.Task.WaitAsync(Guard);
            using (new RuntimeScope(null, right))
            {
                Assert.Equal(SinkDrainResult.Rejected,
                    pipeline.EnqueueAndFlush(new("buyer@example.org"), _ => Assert.Fail()));
                Assert.True(pipeline.TryEnqueueExplicit(new("pending")));
                Assert.False(pipeline.TryEnqueue(new("full")));
            }
            Assert.Equal(1, Assert.Single(left.Health.Sinks.Snapshot()).Pending);
            var snapshot = Assert.Single(right.Health.Sinks.Snapshot());
            Assert.Equal(1, snapshot.Pending);
            Assert.Equal(2, snapshot.Dropped);
        }
        finally { release.TrySetResult(); }
        pipeline.Dispose();
        using (new RuntimeScope(null, left)) Assert.False(pipeline.TryEnqueue(new("closed")));
        Assert.Equal(new SuperSinkStatus(nameof(Destination), 1, 1, 1, 0), Assert.Single(left.Health.Sinks.Snapshot()));
        Assert.Equal(new SuperSinkStatus(nameof(Destination), 1, 1, 2, 0), Assert.Single(right.Health.Sinks.Snapshot()));
        Assert.Equal(3, pipeline.DroppedCount);
    }

    [Fact]
    public void ManyClosedDestinationsShareTheRunWarningLimitButRetainTheirOwnDropCounts()
    {
        var host = JobRuntime.Create(ExecutorFeatureKeys.LogMessage);
        var run = new RunConfiguration(runtime: host.Executor);
        using var scope = new RuntimeScope(host.Executor, run);
        for (int i = 0; i < 8; i++)
        {
            var pipeline = new SinkPipeline(new Destination(), new() { DiagnosticName = $"Test{i}" });
            pipeline.Dispose();
            pipeline.AdmitDeferred(new("late"));
        }
        Assert.Equal(3, host.Messages.Count(message => message.Contains("SUPER-D008")));
        var sinks = run.Health.Sinks.Snapshot();
        Assert.Equal(8, sinks.Count);
        Assert.All(sinks, sink => Assert.Equal(1, sink.Dropped));
    }

    [Fact]
    public void DeferredDropsWarnOnceForEachRunSharingTheSink()
    {
        var pipeline = new SinkPipeline(new Destination());
        pipeline.Dispose();
        for (int i = 0; i < 2; i++)
        {
            var host = JobRuntime.Create(ExecutorFeatureKeys.LogMessage);
            var run = new RunConfiguration(runtime: host.Executor);
            using var scope = new RuntimeScope(host.Executor, run);
            pipeline.AdmitDeferred(new("one"));
            pipeline.AdmitDeferred(new("two"));
            Assert.Equal(2, Assert.Single(run.Health.Sinks.Snapshot()).Dropped);
            Assert.Single(host.Messages, message => message.Contains("SUPER-D008"));
        }
    }

    [Fact]
    public void ExplicitContextWinsOverOuterWorkflowAndReceiptsUseTheRedactedSnapshot()
    {
        var outer = new RunConfiguration(inputs: new() { [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"drop"}""" });
        var sent = new List<SinkEvent>();
        using var pipeline = new SinkPipeline(new Destination(batch =>
        {
            sent.AddRange(batch);
            return ValueTask.CompletedTask;
        }));
        SinkEvent? receipt = null;
        SinkDiagnostics? inner = null;
        Func<ActivityContext, string> submit = context =>
        {
            using var scope = new RuntimeScope(null, outer);
            inner = SuperExtensions.StateFor(context).Health.Sinks;
            Assert.True(pipeline.TryEnqueueExplicit(new("first"), context));
            Assert.Equal(SinkDrainResult.Drained,
                pipeline.EnqueueAndFlush(new("buyer@example.org"), item => receipt = item, context));
            return "submitted";
        };
        var root = new WriteMessage { Message = new InArgument<string>(context => submit(context)) };
        new WorkflowInvoker(root).UseSuperExtensions(root).Invoke(Guard);
        Assert.Same(receipt, sent[1]);
        Assert.Equal("[redacted]", sent[1].Name);
        Assert.Empty(outer.Health.Sinks.Snapshot());
        Assert.Equal(new SuperSinkStatus(nameof(Destination), 2, 2, 0, 0), Assert.Single(inner!.Snapshot()));
    }

    [Fact]
    public void DiscardedAndSampledActivitiesNeverCountAsSinkDrops()
    {
        var root = new Sequence
        {
            Activities = { new WriteMessage { Message = "before" }, new SuperInitialize(), new WriteMessage { Message = "after" } }
        };
        var settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"slowest":0,"slowRunMs":0}"""
        });
        using var pipeline = new SinkPipeline(new Destination());
        var producer = new Producer(pipeline);
        new WorkflowInvoker(root).UseSuperExtensions(root, [producer], projectSettings: settings).Invoke(Guard);
        Assert.Equal(1, producer.Volume!.Discarded);
        Assert.Equal(1, producer.Volume.SampledOut);
        Assert.Equal(new SuperSinkStatus(nameof(Destination), 1, 1, 0, 0), Assert.Single(producer.Counts!.Snapshot()));
    }

    [Fact]
    public void QueuedWorkDoesNotKeepTheRunOrItsSettingsAlive()
    {
        using var pipeline = new SinkPipeline(new Destination(), new() { BatchDelay = TimeSpan.FromSeconds(30) });
        var (settings, health, counts) = SubmitAndRelease(pipeline);
        for (int attempt = 0; attempt < 5 && (settings.IsAlive || health.IsAlive); attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(settings.IsAlive);
        Assert.False(health.IsAlive);
        Assert.True(pipeline.Flush());
        Assert.Equal(1, Assert.Single(counts.Snapshot()).Exported);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference, SinkDiagnostics) SubmitAndRelease(SinkPipeline pipeline)
    {
        var run = new RunConfiguration();
        using var scope = new RuntimeScope(null, run);
        Assert.True(pipeline.TryEnqueue(new("queued")));
        return (new(run), new(run.Health), run.Health.Sinks);
    }

    private sealed class Producer(SinkPipeline pipeline) : IActivityExtension
    {
        public string Name => "producer";
        public SinkDiagnostics? Counts { get; private set; }
        public ActivityVolumeStatistics? Volume { get; private set; }
        public bool AppliesTo(Activity activity) => activity is WriteMessage or Sequence;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Counts = ((RunConfiguration)RuntimeScope.Settings!).Health.Sinks;
            Volume = context.Run.Volume;
            pipeline.TryEnqueue(new("completed"));
            if (context.IsRoot) context.FlushOnCompletion(() => pipeline.Flush());
        }
    }

    private sealed class Destination(Func<IReadOnlyList<SinkEvent>, ValueTask>? send = null) : ISink
    {
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) =>
            send?.Invoke(batch) ?? ValueTask.CompletedTask;
    }
}

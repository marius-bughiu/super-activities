using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SinkPipelineTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShortDeadline = TimeSpan.FromMilliseconds(100);

    [Fact]
    public void EventSnapshotsPreserveUtcAndCaseWithoutSharingMutableState()
    {
        var source = new Dictionary<string, string> { ["Item"] = "value", ["item"] = "second" };
        var time = DateTime.UtcNow;
        var item = new SinkEvent("step", source, time);
        source.Clear();
        Assert.Equal("step", item.Name);
        Assert.Equal(time, item.EventTime);
        Assert.Equal("value", item.Properties["Item"]);
        Assert.Equal("second", item.Properties["item"]);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)item.Properties).Clear());
        var empty = new SinkEvent("empty", source);
        source.Add("later", "ignored");
        Assert.Empty(empty.Properties);
        Assert.Null(empty.EventTime);
        Assert.Throws<ArgumentException>(() => new SinkEvent("   "));
        Assert.Throws<ArgumentException>(() => new SinkEvent("step", eventTime: DateTime.UnixEpoch.ToLocalTime()));
        Assert.Throws<ArgumentException>(() => new SinkEvent("step", eventTime: DateTime.MinValue));
    }

    [Fact]
    public void InvalidConfigurationDoesNotTransferOwnership()
    {
        var sink = new Probe((_, _) => ValueTask.CompletedTask);
        Assert.Throws<ArgumentNullException>(() => new SinkPipeline(null!));
        SinkOptions[] invalid =
        [
            new() { Capacity = 0 },
            new() { BatchSize = 0 }, new() { BatchSize = 4097 },
            new() { MaxRetries = -1 }, new() { MaxRetries = 11 },
            new() { BatchDelay = TimeSpan.FromTicks(-1) }, new() { BatchDelay = LongDelay.Add(TimeSpan.FromTicks(1)) },
            new() { RetryDelay = TimeSpan.Zero }, new() { RetryDelay = TimeSpan.FromSeconds(31) },
            new() { DrainTimeout = TimeSpan.Zero }, new() { DrainTimeout = TimeSpan.FromSeconds(61) },
        ];
        foreach (var options in invalid)
            Assert.Throws<ArgumentOutOfRangeException>(() => new SinkPipeline(sink, options));
        Assert.False(sink.Disposed.Task.IsCompleted);
        var pipeline = new SinkPipeline(sink);
        Assert.False(pipeline.IsClosing);
        Assert.Throws<ArgumentNullException>(() => pipeline.TryEnqueue(null!));
        Assert.True(pipeline.Flush());
        pipeline.Dispose();
        pipeline.Dispose();
        Assert.True(pipeline.IsClosing);
        Assert.True(sink.Disposed.Task.IsCompleted);
        Assert.Equal(1, sink.DisposeCount);
        Assert.False(pipeline.TryEnqueue(new("too late")));
        Assert.Equal(0, pipeline.AcceptedCount);
        Assert.Equal(1, pipeline.DroppedCount);
    }

    // A destination confirms batches later and in any order. Flushes still follow the admission.
    [Fact]
    public async Task ABatchThatWaitsForItsConfirmationDoesNotHoldBackTheNext()
    {
        var sink = new Confirming();
        var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, MaxRetries = 0, DrainTimeout = Guard });
        for (int i = 0; i < 4; i++) Assert.True(pipeline.TryEnqueue(new("event" + i)));
        await sink.Sent.Task.WaitAsync(Guard);
        var flush = Task.Run(pipeline.Flush);

        sink.Results[1].SetResult(Confirming.All);
        sink.Results[2].SetException(new InvalidOperationException());
        // The sink threw for the last one.
        Assert.True(SpinWait.SpinUntil(() => (pipeline.ExportedCount, pipeline.FailedCount) == (1L, 2L), Guard));
        await Task.Delay(50);
        Assert.False(flush.IsCompleted);
        sink.Results[0].SetResult(Confirming.None);
        Assert.True(await flush.WaitAsync(Guard));
        Assert.Equal((1L, 3L), (pipeline.ExportedCount, pipeline.FailedCount));
        await Task.Run(pipeline.Dispose).WaitAsync(Guard);
        Assert.True(sink.Disposed);
    }

    // The first confirmation can be missing for minutes while thousands of later batches have theirs.
    [Fact]
    public async Task AMissingConfirmationKeepsNothingOfTheBatchesBehindIt()
    {
        const int batches = 300;
        var sink = new Confirming(batches);
        var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, MaxRetries = 0, DrainTimeout = Guard });
        for (int i = 0; i <= batches; i++) Assert.True(pipeline.TryEnqueue(new("event" + i)));
        await sink.Sent.Task.WaitAsync(Guard);
        // In an order without neighbors at first: 7, 14, ..., 1, 8 and so on.
        foreach (int index in Enumerable.Range(1, batches - 1).OrderBy(index => index % 7)) sink.Results[index].SetResult(index % 3 > 0 ? Confirming.All : Confirming.None);
        Assert.True(SpinWait.SpinUntil(() => pipeline.ExportedCount + pipeline.FailedCount == batches, Guard));
        Assert.Equal((200L, 100L), (pipeline.ExportedCount, pipeline.FailedCount));
        object Field(string name) => typeof(SinkPipeline).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pipeline)!;
        // The pipeline counts first and joins the ranges next, under one lock.
        int Pending() { lock (Field("_gate")) return ((System.Collections.ICollection)Field("_unsettled")).Count; }
        Assert.Equal(2, Pending());

        var flush = Task.Run(pipeline.Flush);
        await Task.Delay(50);
        Assert.False(flush.IsCompleted);
        sink.Results[0].SetResult(Confirming.All);
        Assert.True(await flush.WaitAsync(Guard));
        Assert.Equal(0, Pending());
        Assert.Equal((201L, 100L), (pipeline.ExportedCount, pipeline.FailedCount));
        await Task.Run(pipeline.Dispose).WaitAsync(Guard);
    }

    [Fact]
    public async Task ClosingWaitsForConfirmationsAndCancelsThemAtTheLimit()
    {
        var sink = new Confirming();
        var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, DrainTimeout = ShortDeadline });
        Assert.True(pipeline.TryEnqueue(new("event0")));
        await Task.Run(pipeline.Dispose).WaitAsync(Guard);
        await pipeline.Completion.WaitAsync(Guard);
        Assert.Equal((0L, 1L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.True(sink.Disposed);
    }

    // The last events of a run follow. A save of the workflow has no use for the confirmation either.
    [Fact]
    public async Task AWaitUntilTheEventsAreSentNeedsNoConfirmation()
    {
        var sink = new Confirming();
        var pipeline = new SinkPipeline(sink, new() { BatchSize = 10, BatchDelay = Guard, DrainTimeout = Guard });
        Assert.True(pipeline.TryEnqueue(new("event0")));
        long start = Environment.TickCount64;
        await Task.Run(() => pipeline.Settle(pipeline.BeginFlush(start), start, sent: true)).WaitAsync(Guard / 4);
        await Task.Run(() => pipeline.AwaitCheckpoint(pipeline.BeginFlush(start), start + (long)Guard.TotalMilliseconds)).WaitAsync(Guard / 4);
        Assert.Equal((0L, 0L), (pipeline.ExportedCount, pipeline.FailedCount));

        // The summary of a run counts the results, so it waits for them.
        var settled = Task.Run(() => pipeline.Settle(pipeline.BeginFlush(start), start));
        await Task.Delay(50);
        Assert.False(settled.IsCompleted);
        sink.Results[0].SetResult(Confirming.All);
        await settled.WaitAsync(Guard);
        Assert.Equal((1L, 0L), (pipeline.ExportedCount, pipeline.FailedCount));
        await Task.Run(pipeline.Dispose).WaitAsync(Guard);
    }

    // Events 1 and 3 have one result for themselves. The other batches do not matter to whoever waits for them.
    [Fact]
    public async Task ACallerCanWaitForTheResultOfOneEvent()
    {
        var sink = new Confirming(5);
        using var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, MaxRetries = 0, DrainTimeout = Guard });
        var numbers = new List<long?>();
        for (int i = 0; i < 5; i++) numbers.Add(pipeline.TryEnqueueForReceipt(new("event" + i)));
        Assert.Equal([1, 2, 3, 4, 5], numbers.Select(number => number!.Value));
        long start = Environment.TickCount64;
        pipeline.BeginFlush(start);
        Task<bool> Await(int index) => Task.Run(() => pipeline.AwaitReceipt(numbers[index]!.Value, start));
        var results = Enumerable.Range(0, 4).Select(Await).ToArray();
        sink.Results[1].SetResult(Confirming.All);
        Assert.True(await results[1].WaitAsync(Guard));
        sink.Results[2].SetException(new InvalidOperationException("synthetic"));
        Assert.False(await results[2].WaitAsync(Guard));
        sink.Results[3].SetResult(Confirming.None);
        Assert.False(await results[3].WaitAsync(Guard));
        Assert.False(results[0].IsCompleted);
        sink.Results[0].SetResult(Confirming.All);
        Assert.True(await results[0].WaitAsync(Guard));
        // This time is over, so nothing waits any more.
        Assert.False(await Task.Run(() => pipeline.AwaitReceipt(numbers[4]!.Value, start - 2 * (long)Guard.TotalMilliseconds)).WaitAsync(Guard));
        sink.Results[4].SetResult(Confirming.All);
        await Task.Run(pipeline.Dispose).WaitAsync(Guard);
        await pipeline.Completion.WaitAsync(Guard);
        Assert.Null(pipeline.TryEnqueueForReceipt(new("too late")));
        Assert.Equal((3L, 2L), (pipeline.ExportedCount, pipeline.FailedCount));
    }

    // The events next to it could fail or be without a result for longer. They still share their batches.
    [Fact]
    public async Task AnEventWithAReceiptIsAloneInItsBatch()
    {
        var sink = new Confirming(5);
        using var pipeline = new SinkPipeline(sink, new() { BatchSize = 10, BatchDelay = LongDelay, MaxRetries = 0, DrainTimeout = Guard });
        var numbers = new List<long>();
        foreach (string name in new[] { "a", "b", "TEST", "TEST", "c", "TEST", "d", "e" })
            if (name != "TEST") Assert.True(pipeline.TryEnqueue(new(name)));
            else numbers.Add(pipeline.TryEnqueueForReceipt(new(name))!.Value);
        Assert.Equal([3, 4, 6], numbers);
        long start = Environment.TickCount64;
        pipeline.BeginFlush(start);
        // Nothing has a result yet, and the sink takes no more than these.
        await sink.Sent.Task.WaitAsync(Guard);
        Assert.Equal(["a b", "TEST", "TEST", "c", "TEST", "d e"], sink.Batches);
        sink.Results[1].SetResult(Confirming.All);
        sink.Results[2].SetResult(Confirming.None);
        sink.Results[4].SetResult(Confirming.All);
        var results = await Task.Run(() => numbers.Select(number => pipeline.AwaitReceipt(number, start)).ToArray()).WaitAsync(Guard);
        Assert.Equal([true, false, true], results);
        foreach (int other in new[] { 0, 3 }) sink.Results[other].SetResult(Confirming.All);
    }

    // The runtime reports an exception that nobody read, and a host can end the process for it.
    [Fact]
    public async Task AFailedConfirmationLeavesNoUnobservedException()
    {
        const string text = "synthetic confirmation failure";
        var unobserved = new List<string>();
        void Observe(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            if (args.Exception.InnerExceptions.Any(error => error.Message == text)) lock (unobserved) unobserved.Add(text);
        }
        TaskScheduler.UnobservedTaskException += Observe;
        try
        {
            for (int i = 0; i < 3; i++) await FailAsync(late: i > 0);
            for (int i = 0; i < 5; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.Empty(unobserved);
        }
        finally { TaskScheduler.UnobservedTaskException -= Observe; }

        // Keep the tasks out of the frame of the test, so that nothing holds them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static async Task FailAsync(bool late)
        {
            var sink = new Confirming(1);
            if (!late) sink.Results[0].SetException(new InvalidOperationException(text));
            using var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, MaxRetries = 0, DrainTimeout = Guard });
            Assert.True(pipeline.TryEnqueue(new("event")));
            if (late)
            {
                Assert.True(SpinWait.SpinUntil(() => sink.Count == 1, Guard));
                sink.Results[0].SetException(new InvalidOperationException(text));
            }
            Assert.True(await Task.Run(pipeline.Flush).WaitAsync(Guard));
            Assert.Equal(1, pipeline.FailedCount);
        }
    }

    private sealed class Confirming(int results = 3) : IConfirmingSink, IDisposable
    {
        /// <summary>The missing events of a batch with one event.</summary>
        internal static readonly IReadOnlySet<int> All = new HashSet<int>(), None = new HashSet<int> { 0 };
        private int _sent;
        internal int Count => Volatile.Read(ref _sent);
        /// <summary>The names of the events in each batch.</summary>
        internal List<string> Batches { get; } = [];
        internal TaskCompletionSource<IReadOnlySet<int>>[] Results { get; } =
            [.. Enumerable.Range(0, results).Select(_ => new TaskCompletionSource<IReadOnlySet<int>>())];
        internal TaskCompletionSource Sent { get; } = Signal();
        /// <summary>Set to hold back the first step of a batch, which is the sending.</summary>
        internal Task<Task<IReadOnlySet<int>>>? Sending { get; init; }
        internal bool Disposed { get; private set; }
        /// <summary>What each call of Hurry said.</summary>
        internal ConcurrentQueue<long> Hurries { get; } = new();

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken token) => throw new NotSupportedException();

        public void Hurry(long until)
        {
            Hurries.Enqueue(until);
            throw new InvalidOperationException("The queue must go on.");
        }

        public ValueTask<Task<IReadOnlySet<int>>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken token)
        {
            Batches.Add(string.Join(' ', batch.Select(static item => item.Name)));
            if (Sending != null) return new(Sending);
            if (_sent == Results.Length)
            {
                Sent.SetResult();
                throw new InvalidOperationException();
            }
            var result = Results[_sent++];
            token.Register(() => result.TrySetCanceled(token));
            return new(result.Task);
        }

        public void Dispose() => Disposed = true;
    }

    // Only the sink knows that it waits for a better moment, and only the callers know how long they wait for the sink.
    [Fact]
    public async Task ASinkLearnsHowLongAnybodyWaitsForIt()
    {
        var sink = new Confirming();
        var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, DrainTimeout = TimeSpan.FromMinutes(1) });
        // Nothing is missing, and then nobody waits.
        Assert.True(pipeline.Flush());
        Assert.True(pipeline.TryEnqueue(new("first")));
        pipeline.BeginFlush(Environment.TickCount64);
        Assert.Empty(sink.Hurries);

        // The end of a shorter wait takes nothing from a longer one.
        long[] times = [Environment.TickCount64, 0];
        var flush = Task.Run(pipeline.Flush);
        Assert.True(SpinWait.SpinUntil(() => sink.Hurries.Count == 1, Guard));
        times[1] = Environment.TickCount64;
        SinkPipeline.RunWithin(TimeSpan.FromMilliseconds(20), () => Assert.False(pipeline.Flush()));
        Assert.InRange(Assert.Single(sink.Hurries), times[0] + 60_000, times[1] + 60_000);
        sink.Results[0].SetResult(Confirming.All);
        Assert.True(await flush.WaitAsync(Guard));
        Assert.Equal(0, sink.Hurries.Last());

        // The other way round the time grows and shrinks again.
        Assert.True(pipeline.TryEnqueue(new("second")));
        SinkPipeline.RunWithin(TimeSpan.FromMilliseconds(20), () => Assert.False(pipeline.Flush()));
        Assert.Equal(4, sink.Hurries.Count);
        Assert.InRange(sink.Hurries.ElementAt(2), times[1] + 20, Environment.TickCount64 + 20);
        Assert.Equal(0, sink.Hurries.Last());

        // At the end of a run each sink learns it before the wait for the first one.
        long start = pipeline.BeginClose(Environment.TickCount64);
        Assert.Equal((5, start + 60_000), (sink.Hurries.Count, sink.Hurries.Last()));
        sink.Results[1].SetResult(Confirming.All);
        await pipeline.FinishShutdown(start).WaitAsync(Guard);
        Assert.Equal((5, 2L), (sink.Hurries.Count, pipeline.ExportedCount));
    }

    // Before a host saves a workflow, it waits only until the sinks have sent the events.
    [Fact]
    public async Task ACheckpointHurriesOnlyWhileItWaits()
    {
        var sent = new TaskCompletionSource<Task<IReadOnlySet<int>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new Confirming { Sending = sent.Task };
        using var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, DrainTimeout = TimeSpan.FromMinutes(1) });
        Assert.True(pipeline.TryEnqueue(new("event")));
        long through = pipeline.BeginFlush(Environment.TickCount64), until = Environment.TickCount64 + 60_000;
        var checkpoint = Task.Run(() => pipeline.AwaitCheckpoint(through, until));
        Assert.True(SpinWait.SpinUntil(() => !sink.Hurries.IsEmpty, Guard));
        Assert.Equal([until], sink.Hurries);
        sent.SetResult(Task.FromResult(Confirming.All));
        await checkpoint.WaitAsync(Guard);
        Assert.Equal([until, 0], sink.Hurries);
        pipeline.AwaitCheckpoint(through, until);
        Assert.Equal(2, sink.Hurries.Count);
    }

    [Fact]
    public void ACheckpointWithoutTimeLeftDoesNotHurry()
    {
        var sent = new TaskCompletionSource<Task<IReadOnlySet<int>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new Confirming { Sending = sent.Task };
        using var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, DrainTimeout = TimeSpan.FromMinutes(1) });
        Assert.True(pipeline.TryEnqueue(new("event")));
        pipeline.AwaitCheckpoint(pipeline.BeginFlush(Environment.TickCount64), Environment.TickCount64);
        Assert.Empty(sink.Hurries);
        sent.SetResult(Task.FromResult(Confirming.All));
    }

    [Fact]
    public async Task AFullQueueDoesNotWaitForAnUnreachableBatchSize()
    {
        var sent = Signal();
        using var pipeline = new SinkPipeline(new Probe((_, _) =>
        {
            sent.TrySetResult();
            return ValueTask.CompletedTask;
        }), new() { Capacity = 1, BatchDelay = LongDelay });
        Assert.True(pipeline.TryEnqueue(new("only")));
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task ExplicitCallerWaitsOnlyThroughItsOwnBatch()
    {
        var first = Signal();
        var advance = Signal();
        var stall = Signal();
        var second = Signal();
        using var pipeline = new SinkPipeline(new Probe(async (batch, _) =>
        {
            if (batch.Single().Name == "first")
            {
                first.SetResult();
                await advance.Task.WaitAsync(Guard);
            }
            else
            {
                second.SetResult();
                await stall.Task.WaitAsync(Guard);
            }
        }), new() { BatchSize = 1, Capacity = 1, DrainTimeout = Guard });
        try
        {
            var waiter = Task.Factory.StartNew(() => pipeline.EnqueueAndFlush(new("first")),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await first.Task.WaitAsync(Guard);
            Assert.True(pipeline.TryEnqueue(new("second")));
            Assert.Equal(SinkDrainResult.Rejected, pipeline.EnqueueAndFlush(new("extra")));
            advance.SetResult();
            await second.Task.WaitAsync(Guard);
            Assert.Equal(SinkDrainResult.Drained, await waiter.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, pipeline.ExportedCount);
            Assert.Equal(1, pipeline.DroppedCount);
        }
        finally
        {
            advance.TrySetResult();
            stall.TrySetResult();
        }
        Assert.True(pipeline.Flush());
        Assert.Equal(2, pipeline.ExportedCount);
    }

    [Fact]
    public void RetriesKeepTheSameReadOnlyBatchAheadOfLaterEvents()
    {
        var attempts = new ConcurrentQueue<IReadOnlyList<SinkEvent>>();
        var calls = 0;
        var sink = new Probe((batch, _) =>
        {
            attempts.Enqueue(batch);
            return Interlocked.Increment(ref calls) switch
            {
                1 => throw new InvalidOperationException(),
                2 => FailAfterYield(),
                _ => ValueTask.CompletedTask,
            };
        });
        using var pipeline = new SinkPipeline(sink, new()
        {
            BatchSize = 2,
            BatchDelay = LongDelay,
            RetryDelay = TimeSpan.FromMilliseconds(1),
            DrainTimeout = Guard,
        });
        foreach (var name in new[] { "a", "b", "c", "d", "e" })
            Assert.True(pipeline.TryEnqueue(new(name)));
        Assert.True(pipeline.Flush());
        Assert.Equal(new[] { "ab", "ab", "ab", "cd", "e" },
            attempts.Select(items => string.Concat(items.Select(item => item.Name))));
        Assert.Throws<NotSupportedException>(() => ((IList<SinkEvent>)attempts.First()).Clear());
        Assert.Equal(5, pipeline.ExportedCount);
        Assert.Equal(2, pipeline.RetryCount);
        Assert.Equal(0, pipeline.FailedCount);
        Assert.Equal(0, pipeline.DroppedCount);

        static async ValueTask FailAfterYield()
        {
            await Task.Yield();
            throw new IOException();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ExhaustedBatchIsCountedPerEventAndDoesNotBlockLaterDelivery(int retries)
    {
        var sink = new Probe((batch, _) => batch[0].Name == "bad"
            ? ValueTask.FromException(new IOException()) : ValueTask.CompletedTask);
        using var pipeline = new SinkPipeline(sink, new()
        {
            BatchSize = 2,
            BatchDelay = LongDelay,
            MaxRetries = retries,
            RetryDelay = TimeSpan.FromMilliseconds(1),
        });
        Assert.True(pipeline.TryEnqueue(new("bad")));
        Assert.True(pipeline.TryEnqueue(new("same batch")));
        Assert.True(pipeline.TryEnqueue(new("recovered")));
        Assert.True(pipeline.Flush());
        Assert.Equal(3, pipeline.AcceptedCount);
        Assert.Equal(2, pipeline.FailedCount);
        Assert.Equal(1, pipeline.ExportedCount);
        Assert.Equal(retries, pipeline.RetryCount);
        Assert.Equal(0, pipeline.DroppedCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialBatchExportsWithoutFlushOrWorkflowExecutionContext(bool suppressFlow)
    {
        var ambient = new AsyncLocal<string?> { Value = "job context" };
        var sent = Signal();
        string? inherited = null;
        bool onPool = true;
        using var pipeline = new SinkPipeline(new Probe((_, _) =>
        {
            inherited = ambient.Value;
            onPool = Thread.CurrentThread.IsThreadPoolThread;
            sent.TrySetResult();
            return ValueTask.CompletedTask;
        }), new() { BatchDelay = TimeSpan.FromMilliseconds(5) });
        using (suppressFlow ? ExecutionContext.SuppressFlow() : (AsyncFlowControl?)null)
        {
            Assert.True(pipeline.TryEnqueue(new("partial")));
            Assert.Equal(suppressFlow, ExecutionContext.IsFlowSuppressed());
        }
        await sent.Task.WaitAsync(Guard);
        Assert.Null(inherited);
        Assert.False(onPool);
        Assert.Equal("job context", ambient.Value);
    }

    [Fact]
    public async Task FullQueueRejectsNewWritesImmediatelyWhileAnotherSinkDrains()
    {
        var entered = Signal();
        var release = Signal();
        var recorded = new ConcurrentQueue<string>();
        var sink = new Probe(async (batch, _) =>
        {
            foreach (var item in batch) recorded.Enqueue(item.Name);
            entered.TrySetResult();
            await release.Task.WaitAsync(Guard);
        });
        using var stalled = new SinkPipeline(sink, new() { Capacity = 2, BatchSize = 1 });
        using var healthy = new SinkPipeline(new Probe((_, _) => ValueTask.CompletedTask));
        try
        {
            Assert.True(stalled.TryEnqueue(new("first")));
            await entered.Task.WaitAsync(Guard);
            Assert.True(stalled.TryEnqueue(new("second")));
            Assert.True(stalled.TryEnqueue(new("third")));
            var writes = Enumerable.Range(0, 100).Select(_ => Task.Run(() => stalled.TryEnqueue(new("drop"))));
            var results = await Task.WhenAll(writes).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.All(results, accepted => Assert.False(accepted));
            Assert.Equal(results.Length, stalled.DroppedCount);
            Assert.Equal(3, stalled.AcceptedCount);
            Assert.True(healthy.TryEnqueue(new("independent")));
            Assert.True(healthy.Flush());
            Assert.Equal(1, healthy.ExportedCount);
            Assert.Equal(0, stalled.ExportedCount);
            Assert.Equal("first", Assert.Single(recorded));
        }
        finally { release.TrySetResult(); }
        Assert.True(stalled.Flush());
        Assert.True(stalled.Flush());
        Assert.Equal(new[] { "first", "second", "third" }, recorded);
        Assert.Equal(3, stalled.ExportedCount);
        Assert.Equal(0, stalled.FailedCount);
    }

    [Fact]
    public async Task ShutdownCancelsLongRetryDelay()
    {
        var attempted = Signal();
        var sink = new Probe((_, _) =>
        {
            attempted.TrySetResult();
            throw new IOException();
        });
        using var pipeline = new SinkPipeline(sink, new()
        {
            BatchSize = 1, RetryDelay = LongDelay, DrainTimeout = ShortDeadline,
        });
        Assert.True(pipeline.TryEnqueue(new("retry")));
        await attempted.Task.WaitAsync(Guard);
        pipeline.Dispose();
        await sink.Disposed.Task.WaitAsync(Guard);
        Assert.Equal(1, pipeline.FailedCount);
        Assert.Equal(0, pipeline.RetryCount);
        Assert.Equal(0, pipeline.ExportedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloseIsBoundedEvenIfExportAndCancellationCallbacksBlock(bool flushFirst)
    {
        var entered = Signal();
        var cancelled = Signal();
        var releaseExport = Signal();
        using var releaseCallback = new ManualResetEventSlim();
        var sink = new Probe(async (_, token) =>
        {
            using var registration = token.Register(() =>
            {
                cancelled.TrySetResult();
                releaseCallback.Wait(Guard);
                throw new InvalidOperationException();
            });
            entered.TrySetResult();
            // Simulate an exporter that ignores cancellation until its transport is released.
            await releaseExport.Task.WaitAsync(Guard);
            token.ThrowIfCancellationRequested();
        });
        using var pipeline = new SinkPipeline(sink, new() { BatchSize = 1, DrainTimeout = ShortDeadline });
        try
        {
            Assert.True(pipeline.TryEnqueue(new("pending")));
            await entered.Task.WaitAsync(Guard);
            if (flushFirst) Assert.False(pipeline.Flush());
            await CloseOnCaller(pipeline);
            await cancelled.Task.WaitAsync(Guard);
            Assert.False(sink.Disposed.Task.IsCompleted);
            Assert.False(pipeline.TryEnqueue(new("closed")));
        }
        finally
        {
            releaseCallback.Set();
            releaseExport.TrySetResult();
        }
        await sink.Disposed.Task.WaitAsync(Guard);
        Assert.Equal(1, sink.DisposeCount);
        Assert.Equal(1, pipeline.FailedCount);
        Assert.Equal(0, pipeline.RetryCount);
    }

    [Fact]
    public async Task SlowThrowingDisposalStaysOnTheWorkerAndRunsOnce()
    {
        var entered = Signal();
        using var release = new ManualResetEventSlim();
        var sink = new Probe((_, _) => ValueTask.CompletedTask, () =>
        {
            entered.TrySetResult();
            release.Wait(Guard);
            throw new InvalidOperationException();
        });
        using var pipeline = new SinkPipeline(sink, new() { DrainTimeout = ShortDeadline });
        try
        {
            await CloseOnCaller(pipeline);
            await entered.Task.WaitAsync(Guard);
            Assert.False(sink.Disposed.Task.IsCompleted);
            pipeline.Dispose();
        }
        finally { release.Set(); }
        await sink.Disposed.Task.WaitAsync(Guard);
        Assert.Equal(1, sink.DisposeCount);
    }

    [Fact]
    public async Task PluginUnloadClosesAllOfItsPipelinesAndRejectsLateRegistration()
    {
        var context = new AssemblyLoadContext("sink-test", isCollectible: true);
        var sent = new ConcurrentQueue<string>();
        Func<IReadOnlyList<SinkEvent>, CancellationToken, ValueTask> send = (batch, _) =>
        {
            foreach (var item in batch) sent.Enqueue(item.Name);
            return ValueTask.CompletedTask;
        };
        var count = 0;
        var lastClosed = Signal();
        ISink Create() => InPlugin(context, send, () =>
        {
            if (Interlocked.Increment(ref count) == 3) lastClosed.TrySetResult();
        });
        var options = new SinkOptions { BatchDelay = LongDelay, DrainTimeout = Guard };
        using var first = new SinkPipeline(Create(), options);
        using var second = new SinkPipeline(Create(), options);
        var late = Create();
        try
        {
            Assert.True(first.TryEnqueue(new("first")));
            Assert.True(second.TryEnqueue(new("second")));
        }
        finally { context.Unload(); }
        Assert.Equal(new[] { "first", "second" }, sent.Order());
        Assert.Equal(2, count);
        using var rejected = new SinkPipeline(late);
        Assert.False(rejected.TryEnqueue(new("late")));
        await lastClosed.Task.WaitAsync(Guard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASinkThatDidNotSettleGetsNoSecondTimeoutAndIsStillReported(bool together)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using var scope = new RuntimeScope(runtime, null);
        using var pipeline = new SinkPipeline(new Probe(async (_, token) => await Task.Delay(Timeout.Infinite, token)),
            new() { BatchDelay = TimeSpan.Zero, DrainTimeout = TimeSpan.FromMilliseconds(1500), ReportShutdownTimeout = true });
        Assert.True(pipeline.TryEnqueue(new("step")));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        SinkPipeline.ShareTimeouts(() =>
        {
            // Twice, as at the end of a run with a summary.
            for (int i = 0; i < 2; i++)
            {
                long start = Environment.TickCount64;
                pipeline.Settle(pipeline.BeginFlush(start), start);
            }
            Assert.Empty(((RecordingExecutorRuntime)runtime).Messages);
            if (together) SinkShutdown.Drain([pipeline]);
            else pipeline.Dispose();
        });
        Assert.InRange(clock.ElapsedMilliseconds, 1400, 2900);
        Assert.EndsWith("[SUPER-D019]", Assert.Single(((RecordingExecutorRuntime)runtime).Messages));
    }

    // Each sink has a warning for a Robot log that hangs: its time is over, or it cannot close. The other ones still learn
    // that their time is over, and the caller goes on.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ARobotLogThatHangsKeepsNoSinkAlive(bool together, bool delivers)
    {
        using var stalled = new ManualResetEventSlim();
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)runtime;
        int waiting = 0;
        robot.Logging = _ =>
        {
            Interlocked.Increment(ref waiting);
            stalled.Wait(3 * Guard);
        };
        SinkPipeline[] Open()
        {
            using var scope = new RuntimeScope(runtime, null);
            return [.. Enumerable.Range(0, 3).Select(_ => new SinkPipeline(
                new Probe(async (_, token) => await Task.Delay(delivers ? TimeSpan.Zero : Timeout.InfiniteTimeSpan, token),
                    delivers ? () => throw new InvalidOperationException("synthetic") : null),
                new() { BatchDelay = TimeSpan.Zero, MaxRetries = 0, DrainTimeout = ShortDeadline }))];
        }
        var pipelines = Open();
        try
        {
            Assert.All(pipelines, pipeline => Assert.True(pipeline.TryEnqueue(new("step"))));
            await Task.Run(() =>
            {
                if (together) SinkShutdown.Drain(pipelines);
                else foreach (var pipeline in pipelines) pipeline.Dispose();
            }).WaitAsync(Guard);
            await Task.WhenAll(pipelines.Select(pipeline => pipeline.Completion)).WaitAsync(Guard);
            Assert.All(pipelines, pipeline => Assert.Equal(delivers ? (1, 0) : (0, 1), (pipeline.ExportedCount, pipeline.FailedCount)));
            Assert.True(waiting >= 3);
            Assert.Empty(robot.Messages);
        }
        finally { stalled.Set(); }
    }

    // Only an event that the sink does not have yet can be lost. Its cleanup can hang too.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AWarningTellsAHangingCleanupFromEventsThatMayBeLost(bool together, bool delivers)
    {
        using var stalled = new ManualResetEventSlim();
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)runtime;
        SinkPipeline pipeline;
        using (new RuntimeScope(runtime, null))
            pipeline = new(new Probe(async (_, token) => await Task.Delay(delivers ? TimeSpan.Zero : Timeout.InfiniteTimeSpan, token), () => stalled.Wait(3 * Guard)),
                new() { BatchDelay = TimeSpan.Zero, MaxRetries = 0, DrainTimeout = ShortDeadline });
        try
        {
            Assert.True(pipeline.TryEnqueue(new("step")));
            Assert.True(!delivers || SpinWait.SpinUntil(() => pipeline.ExportedCount == 1, Guard));
            await Task.Run(() =>
            {
                if (together) SinkShutdown.Drain([pipeline]);
                else pipeline.Dispose();
            }).WaitAsync(Guard);
            Assert.True(SpinWait.SpinUntil(() => { lock (robot.Messages) return robot.Messages.Count > 0; }, Guard));
        }
        finally { stalled.Set(); }
        await pipeline.Completion.WaitAsync(Guard);
        string message = Assert.Single(robot.Messages);
        Assert.Equal(delivers, message.Contains("Sink cleanup timed out after all events were processed."));
        Assert.Equal(!delivers, message.Contains("Unsent telemetry may be lost."));
    }

    // Whoever waits for one event reports only this one. The events before it can be lost too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReceiptThatComesTooLateHidesNoWarningAtTheEnd(bool together)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        SinkPipeline pipeline;
        using (new RuntimeScope(runtime, null))
            pipeline = new(new Probe(async (_, token) => await Task.Delay(Timeout.InfiniteTimeSpan, token)),
                new() { BatchDelay = TimeSpan.Zero, MaxRetries = 0, DrainTimeout = ShortDeadline });
        Assert.True(pipeline.TryEnqueue(new("step")));
        await Task.Run(() =>
        {
            long number = pipeline.TryEnqueueForReceipt(new("test"))!.Value, start = Environment.TickCount64;
            pipeline.BeginFlush(start);
            // Neither delivered nor lost.
            Assert.Null(pipeline.AwaitResult(number, start));
            if (together) SinkShutdown.Drain([pipeline]);
            else pipeline.Dispose();
        }).WaitAsync(Guard);
        await pipeline.Completion.WaitAsync(Guard);
        Assert.Contains("Unsent telemetry may be lost.", Assert.Single(((RecordingExecutorRuntime)runtime).Messages));
    }

    // Two waits after each other would take a second longer. Only one of three attempts has to show that there is no other wait,
    // because a busy machine can hold up each of them.
    [Fact]
    public async Task SinksAndARobotLogThatHangShareOneMoreSecond()
    {
        long best = long.MaxValue;
        for (int i = 0; i < 3 && best > 1900; i++)
        {
            using var stalled = new ManualResetEventSlim();
            var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            ((RecordingExecutorRuntime)runtime).Logging = _ => stalled.Wait(3 * Guard);
            SinkPipeline[] pipelines;
            using (new RuntimeScope(runtime, null))
                pipelines = [.. Enumerable.Range(0, 2).Select(_ => new SinkPipeline(new Probe((_, _) => { stalled.Wait(3 * Guard); return ValueTask.CompletedTask; }),
                    new() { BatchDelay = TimeSpan.Zero, MaxRetries = 0, DrainTimeout = ShortDeadline }))];
            try
            {
                Assert.All(pipelines, pipeline => Assert.True(pipeline.TryEnqueue(new("step"))));
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await Task.Run(() => SinkShutdown.Drain(pipelines, ends: true)).WaitAsync(Guard);
                best = Math.Min(best, clock.ElapsedMilliseconds - (long)ShortDeadline.TotalMilliseconds);
            }
            finally { stalled.Set(); }
            await Task.WhenAll(pipelines.Select(pipeline => pipeline.Completion)).WaitAsync(Guard);
        }
        Assert.InRange(best, 900, 1900);
    }

    // The events before the last ones finish shortly before their time is over. The last ones get the rest and no new timeout.
    [Fact]
    public void ASlowSinkGetsOneTimeoutForTheWholeEndOfARun()
    {
        int calls = 0;
        using var pipeline = new SinkPipeline(new Probe(async (_, token) =>
                await Task.Delay(++calls == 1 ? TimeSpan.FromMilliseconds(1800) : Timeout.InfiniteTimeSpan, token)),
            new() { BatchSize = 1, MaxRetries = 0, DrainTimeout = TimeSpan.FromSeconds(4), ReportShutdownTimeout = false });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        SinkPipeline.ShareTimeouts(() =>
        {
            Assert.True(pipeline.TryEnqueue(new("step")));
            long start = Environment.TickCount64;
            pipeline.Settle(pipeline.BeginFlush(start), start);
            // Whether or not the step is done, there is time for this one.
            Assert.InRange(clock.ElapsedMilliseconds, 1700, 3500);
            Assert.True(pipeline.TryEnqueue(new("last")));
            Assert.False(pipeline.Flush());
        });
        Assert.InRange(clock.ElapsedMilliseconds, 3900, 5500);
    }

    // Both get their close request at once. The wait for the first one is no time that the second one has lost.
    [Fact]
    public void SinksThatCloseTogetherHaveTheSameEnd()
    {
        var budget = new object();
        SinkPipeline Queue(TimeSpan wait)
        {
            var queue = new SinkPipeline(new Probe(async (_, token) => await Task.Delay(wait, token)),
                new() { BatchDelay = TimeSpan.Zero, MaxRetries = 0, DrainTimeout = TimeSpan.FromSeconds(2), ReportShutdownTimeout = false }) { Budget = budget };
            Assert.True(queue.TryEnqueue(new("last")));
            return queue;
        }
        using var first = Queue(TimeSpan.FromSeconds(1));
        using var second = Queue(Timeout.InfiniteTimeSpan);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        SinkPipeline.ShareTimeouts(() => SinkShutdown.Drain([first, second]));
        Assert.True(clock.ElapsedMilliseconds >= 1900, $"The second sink was given up after {clock.ElapsedMilliseconds} ms.");
        Assert.Equal(1, first.ExportedCount);
    }

    [Fact]
    public async Task PluginShutdownHonorsShortDeadlineBeforeWaitingForSlowerSink()
    {
        var context = new AssemblyLoadContext("sink-deadlines", isCollectible: true);
        var release = Signal();
        var shortClosed = Signal();
        // Register the longest deadline first. Its transport cannot finish until cancellation
        // reaches the short-deadline sink. Waiting in registration order would block both.
        using var patient = new SinkPipeline(InPlugin(context, async (_, token) =>
        {
            await release.Task.WaitAsync(Guard);
            token.ThrowIfCancellationRequested();
        }), new() { BatchDelay = LongDelay, DrainTimeout = Guard });
        using var bounded = new SinkPipeline(InPlugin(context, async (_, token) =>
        {
            using var registration = token.Register(() => release.TrySetResult());
            await release.Task.WaitAsync(Guard);
            token.ThrowIfCancellationRequested();
        }, () => shortClosed.TrySetResult()), new()
        {
            BatchDelay = LongDelay, DrainTimeout = ShortDeadline, ReportShutdownTimeout = false,
        });
        try
        {
            Assert.True(patient.TryEnqueue(new("long")));
            Assert.True(bounded.TryEnqueue(new("short")));
            await Task.Factory.StartNew(context.Unload, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(2));
            await shortClosed.Task.WaitAsync(Guard);
            Assert.Equal(1, patient.ExportedCount);
            Assert.Equal(1, bounded.FailedCount);
            Assert.Equal(0, bounded.RetryCount);
        }
        finally
        {
            release.TrySetResult();
            context.Unload();
        }
    }

    // Only the sink lives in the plugin. Both the host and the plugin use the same Extensions assembly.
    internal static ISink InPlugin(AssemblyLoadContext context,
        Func<IReadOnlyList<SinkEvent>, CancellationToken, ValueTask> send, Action? dispose = null)
    {
        // Loading another copy of this whole test assembly makes its legacy XAML extension
        // names ambiguous in CoreWF. Give the fixture its own unique package identity.
        using var scope = context.EnterContextualReflection();
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Probe" + Guid.NewGuid().ToString("N")),
            AssemblyBuilderAccess.RunAndCollect);
        var type = assembly.DefineDynamicModule("Test").DefineType("Sink", TypeAttributes.Public, typeof(PluginSink))
            .CreateType()!;
        Assert.Same(context, AssemblyLoadContext.GetLoadContext(type.Assembly));
        var plugin = (PluginSink)Activator.CreateInstance(type)!;
        plugin.Inner = new Probe(send, dispose);
        return plugin;
    }

    public class PluginSink : ISink, IDisposable
    {
        internal ISink Inner = null!;
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) =>
            Inner.ExportAsync(batch, cancellationToken);
        public void Dispose() => ((IDisposable)Inner).Dispose();
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Keep an independent guard so a regression that waits synchronously fails instead of hanging the suite.
    private static Task CloseOnCaller(SinkPipeline pipeline) => Task.Factory.StartNew(pipeline.Dispose,
        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(2));

    private sealed class Probe(Func<IReadOnlyList<SinkEvent>, CancellationToken, ValueTask> send,
        Action? dispose = null) : ISink, IDisposable
    {
        internal readonly TaskCompletionSource Disposed = Signal();
        internal int DisposeCount;

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) =>
            send(batch, cancellationToken);

        public void Dispose()
        {
            Interlocked.Increment(ref DisposeCount);
            try { dispose?.Invoke(); }
            finally { Disposed.TrySetResult(); }
        }
    }
}

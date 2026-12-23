using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using Super.TestFixtures;
using Xunit;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Extensions.Tests;

public sealed class ActivityTimingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task DelayUsesTheRuntimeIntervalEvenWhenBothRecordsReplayAfterTheWait()
    {
        var target = TimeSpan.FromMilliseconds(200);
        var upper = TimeSpan.FromMilliseconds(400);
        // A system timer can fire just before 200 ms. Drive the real Delay bookmark
        // from the test host after the requested interval, then check every timestamp
        // against the independent CoreWF observer. Retry only on a slow host.
        for (int attempt = 1; ; attempt++)
        {
            var delay = new Delay { Duration = target };
            var root = new Sequence { Activities = { delay, new SuperInitialize() } };
            var observer = new Observer();
            var app = new WorkflowApplication(root);
            var timer = new TestTimer();
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            app.Extensions.Add(timer);
            app.Extensions.Add(observer);
            app.Idle = _ => idle.TrySetResult();
            app.Unloaded = _ => done.TrySetResult();
            app.Aborted = e =>
            {
                idle.TrySetException(e.Reason);
                done.TrySetException(e.Reason);
            };
            SuperExtensions.Register(observer);
            try
            {
                app.Run(Timeout);
                await idle.Task.WaitAsync(Timeout);
                Assert.Equal(target, timer.Requested);
                Assert.Empty(observer.Calls);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(timer.Requested);
                while (clock.Elapsed < timer.Requested) await Task.Delay(1);
                Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(timer.Bookmark, null, Timeout));
                await done.Task.WaitAsync(Timeout);
            }
            finally { SuperExtensions.Clear(); }

            observer.AssertTiming();
            var records = observer.Records.Where(r => r.Activity.Id == delay.Id).ToArray();
            Assert.Equal(2, records.Length);
            var elapsed = records[1].EventTime - records[0].EventTime;
            if (attempt < 3 && elapsed > upper) continue;
            var closed = Assert.Single(observer.Calls, c => c.Activity.Id == delay.Id && c.State == "Closed");
            Assert.InRange(closed.Duration!.Value, target, upper);
            return;
        }
    }

    private sealed class TestTimer : TimerExtension
    {
        internal TimeSpan Requested { get; private set; }
        internal Bookmark Bookmark { get; private set; } = null!;

        protected override void OnRegisterTimer(TimeSpan timeout, Bookmark bookmark) =>
            (Requested, Bookmark) = (timeout, bookmark);
        protected override void OnCancelTimer(Bookmark bookmark) { }
    }

    [Fact]
    public void RepeatedParallelBranchesPairByInstanceAndKeepRecordOrder()
    {
        var branches = new Parallel
        {
            Branches = { new Delay { Duration = TimeSpan.FromMilliseconds(10) }, new Sequence() }
        };
        var root = new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2, 3 }),
            Body = new ActivityAction<int> { Handler = branches }
        };
        var observer = new Observer();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(observer);
        invoker.Invoke(Timeout);

        observer.AssertTiming();
        Assert.Equal(3, observer.Calls.Where(c => c.Activity.Id == branches.Id)
            .Select(c => c.Activity.InstanceId).Distinct().Count());
    }

    [Fact]
    public async Task ParallelInstancesOfATrackedSubtreeKeepIndependentStarts()
    {
        var body = new WaitForIteration();
        var root = new ParallelForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2 }),
            Body = new ActivityAction<int> { Handler = body }
        };
        var observer = new Observer(body);
        var app = new WorkflowApplication(root).UseSuperExtensions(body, [observer]);
        app.Extensions.Add(observer);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => done.TrySetResult();
        app.Aborted = e =>
        {
            done.TrySetException(e.Reason);
            idle.TrySetException(e.Reason);
        };
        app.Completed = e =>
        {
            if (e.TerminationException is { } error)
            {
                idle.TrySetException(error);
                done.TrySetException(error);
            }
        };
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        var bookmarks = app.GetBookmarks(Timeout);
        Assert.Equal(2, bookmarks.Count);
        Assert.Equal(2, observer.Calls.Count);
        Assert.All(observer.Calls, c => Assert.True(c.IsRoot && c.ActivityState == ActivityState.Executing));
        idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(bookmarks[0].BookmarkName, null, Timeout));
        await idle.Task.WaitAsync(Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(bookmarks[1].BookmarkName, null, Timeout));
        await done.Task.WaitAsync(Timeout);

        observer.AssertTiming();
        Assert.Equal(2, observer.Calls.Count(c => c.Duration.HasValue));
    }

    // CoreWF cancels the second branch without running it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABranchThatNeverRanIsKnownOnlyWhenTheWholeWorkflowIsTracked(bool subtree)
    {
        var branches = new Parallel { CompletionCondition = true, Branches = { new WriteLine(), new WriteLine() } };
        var root = new Sequence { Activities = { branches } };
        var observer = new Observer();
        new WorkflowInvoker(root).UseSuperExtensions(subtree ? branches : root, [observer]).Invoke(Timeout);

        var ended = observer.Calls.Where(call => call.ActivityState != ActivityState.Executing).ToDictionary(call => call.Activity.Id);
        var (ran, unstarted) = (ended[branches.Branches[0].Id], ended[branches.Branches[1].Id]);
        Assert.Equal((ActivityState.Closed, ActivityState.Canceled), (ran.ActivityState, unstarted.ActivityState));
        Assert.False(ran.NeverRan);
        Assert.Null(unstarted.Duration);
        Assert.Equal(!subtree, unstarted.NeverRan);
    }

    private sealed class WaitForIteration : NativeActivity
    {
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context)
            => context.CreateBookmark(context.ActivityInstanceId, Continue);
        private void Continue(NativeActivityContext context, Bookmark bookmark, object value) { }
    }

    [Fact]
    public void FaultedActivityHasADuration()
    {
        var root = new Fail();
        var observer = new Observer();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(observer);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Timeout));

        observer.AssertTiming();
        Assert.Equal(ActivityState.Faulted, observer.Calls[^1].ActivityState);
    }

    [Fact]
    public async Task CanceledActivityHasADuration()
    {
        var root = new WaitForSignal();
        var observer = new Observer();
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [observer]);
        app.Extensions.Add(observer);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => done.TrySetResult();
        app.Aborted = e => done.TrySetException(e.Reason);
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        app.Cancel(Timeout);
        await done.Task.WaitAsync(Timeout);

        observer.AssertTiming();
        Assert.Equal(ActivityState.Canceled, observer.Calls[^1].ActivityState);
    }

    [Fact]
    public void OldCallbacksStillReceiveEventsAndDualImplementationsRunOnlyOnce()
    {
        var old = new Legacy();
        var both = new Both();
        var root = new Sequence();
        new WorkflowInvoker(root).UseSuperExtensions(root, [old, both]).Invoke(Timeout);

        Assert.Equal(new[] { "before", "after" }, old.Callbacks);
        Assert.Equal(new[] { "started", "closed" }, both.Callbacks);
        foreach (var name in new[] { "OnBeforeExecute", "OnAfterExecute" })
        {
            var obsolete = typeof(IActivityExtension).GetMethod(name)!.GetCustomAttribute<ObsoleteAttribute>();
            Assert.NotNull(obsolete);
            Assert.False(obsolete.IsError);
        }
    }

    [Fact]
    public void OldCallSitesForwardToNewImplementationsAndAbsentCallbacksAreOptional()
    {
        var root = new Sequence();
        var observer = new Observer();
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer]).Invoke(Timeout);
        var pair = observer.Calls.ToArray();
        Assert.Equal(2, pair.Length);
        observer.Calls.Clear();
        // Call outside the dispatcher so its failure guards cannot hide a forwarding error.
        IActivityExtension empty = new NoCallbacks();
        empty.OnActivityStarted(pair[0]);
        empty.OnActivityClosed(pair[1]);
        IActivityExtension extension = observer;
#pragma warning disable CS0618 // Call the original interface slots as an existing host would.
        extension.OnBeforeExecute(pair[0]);
        extension.OnAfterExecute(pair[1]);
        Assert.Equal(pair, observer.Calls);
        observer.Calls.Clear();
        IActivityExtension adapter = new Relay(extension);
        adapter.OnBeforeExecute(pair[0]);
        adapter.OnAfterExecute(pair[1]);
#pragma warning restore CS0618
        Assert.Equal(pair, observer.Calls);
    }

    private sealed class Relay(IActivityExtension target) : IActivityExtension
    {
        public string Name => nameof(Relay);
        public bool AppliesTo(Activity activity) => true;
#pragma warning disable CS0618 // An adapter that sends an existing context to an older interface.
        public void OnActivityStarted(ExtensionExecutionContext context) => target.OnBeforeExecute(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => target.OnAfterExecute(context);
#pragma warning restore CS0618
    }

    private sealed class NoCallbacks : IActivityExtension
    {
        public string Name => nameof(NoCallbacks);
        public bool AppliesTo(Activity activity) => true;
    }

    private sealed class Fail : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => throw new InvalidOperationException();
    }

    private class Legacy : IActivityExtension
    {
        public string Name => GetType().Name;
        public bool AppliesTo(Activity activity) => true;
        public List<string> Callbacks { get; } = [];
        public void OnBeforeExecute(ExtensionExecutionContext context) => Callbacks.Add("before");
        public void OnAfterExecute(ExtensionExecutionContext context) => Callbacks.Add("after");
    }

    private sealed class Both : Legacy, IActivityExtension
    {
        public void OnActivityStarted(ExtensionExecutionContext context) => Callbacks.Add("started");
        public void OnActivityClosed(ExtensionExecutionContext context) => Callbacks.Add("closed");
    }

    // Observe the same instance independently through CoreWF and through Super.
    private sealed class Observer(Activity? tracked = null) : TrackingParticipant, IActivityExtension
    {
        public string Name => nameof(Observer);
        public bool AppliesTo(Activity activity) => true;
        public List<ActivityStateRecord> Records { get; } = [];
        public List<ExtensionExecutionContext> Calls { get; } = [];
        public void OnActivityStarted(ExtensionExecutionContext context)
        {
            if (context.ActivityState == ActivityState.Executing) Calls.Add(context);
        }

        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            if (context.ActivityState != ActivityState.Executing) Calls.Add(context);
        }

        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is ActivityStateRecord state && (tracked == null || state.Activity.Id == tracked.Id))
                Records.Add(state);
        }

        public void AssertTiming()
        {
            Assert.NotEmpty(Records);
            Assert.Equal(Records.Select(r => (r.Activity.InstanceId, r.State, r.RecordNumber, r.EventTime)),
                Calls.Select(c => (c.Activity.InstanceId, c.State, c.RecordNumber, c.EventTime)));
            Assert.All(Calls, c => Assert.Equal(DateTimeKind.Utc, c.EventTime.Kind));
            Assert.Equal(Calls.Select(c => c.RecordNumber).Order(), Calls.Select(c => c.RecordNumber));
            foreach (var instance in Calls.GroupBy(c => c.Activity.InstanceId))
            {
                var pair = instance.ToArray();
                Assert.Equal(2, pair.Length);
                Assert.Equal(ActivityState.Executing, pair[0].ActivityState);
                Assert.Null(pair[0].Duration);
                Assert.True(pair[0].RecordNumber < pair[1].RecordNumber);
                Assert.True(pair[0].EventTime <= pair[1].EventTime);
                Assert.Equal(pair[1].EventTime - pair[0].EventTime, pair[1].Duration);
            }
        }
    }
}

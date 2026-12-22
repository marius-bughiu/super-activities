using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using Super.TestFixtures;
using Xunit;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Extensions.Tests;

public sealed class WorkflowLifecycleTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void InvokerReportsOneStartAndCompletionWithTheOriginalTrackingMetadata()
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize() } };
        var observer = new Observer();
        var records = new InstanceRecords();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(records);
        invoker.Invoke(Timeout);

        var start = Assert.Single(observer.Starts);
        var completed = Assert.Single(observer.Completions);
        Assert.Equal(RunOutcome.Closed, completed.Outcome);
        Assert.Equal(start.Run.WorkflowInstanceId, completed.Run.WorkflowInstanceId);
        Assert.Equal(new[] { "Started", "Completed" }, records.Events.Select(e => e.State));
        Assert.Equal(records.Events[0].InstanceId, start.Run.WorkflowInstanceId);
        Assert.Equal(DateTimeKind.Utc, start.EventTime.Kind);
        Assert.Equal(records.Events[0].EventTime, start.EventTime);
        Assert.Equal(records.Events[0].RecordNumber, start.RecordNumber);
        Assert.Equal(records.Events[1].EventTime, completed.EventTime);
        Assert.Equal(records.Events[1].RecordNumber, completed.RecordNumber);
        Assert.True(start.RecordNumber < observer.Scheduled[0].RecordNumber);
        Assert.True(observer.Scheduled[^1].RecordNumber < completed.RecordNumber);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedParallelBranchesUseTheirOwnParentInstances(bool captureArguments)
    {
        var branches = new Parallel
        {
            Branches = { new Sequence { DisplayName = "Left" }, new Sequence { DisplayName = "Right" } }
        };
        var root = new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2 }),
            Body = new ActivityAction<int> { Handler = branches }
        };
        var observer = new Observer();
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments).Invoke(Timeout);

        // A definition ID repeats in the loop. Parallel can schedule siblings before either executes.
        var scheduled = observer.Scheduled.ToDictionary(e => e.Activity.InstanceId);
        var loop = Assert.Single(observer.Scheduled, e => e.Activity.Id == root.Id);
        Assert.Null(loop.ParentInstanceId);
        Assert.Equal(0, loop.Depth);
        var iterations = observer.Scheduled.Where(e => e.Activity.Id == branches.Id).ToArray();
        Assert.Equal(2, iterations.Length);
        foreach (var iteration in iterations)
        {
            Assert.Equal(loop.Activity.InstanceId, iteration.ParentInstanceId);
            Assert.Equal(1, iteration.Depth);
            var children = observer.Scheduled.Where(e => e.ParentInstanceId == iteration.Activity.InstanceId).ToArray();
            Assert.Equal(new[] { "Left", "Right" }, children.Select(e => e.Activity.Name).Order());
            Assert.All(children, e => Assert.Equal(2, e.Depth));
        }

        Assert.Equal(7, scheduled.Count);
        foreach (var (id, expected) in scheduled)
        {
            var calls = observer.Calls.Where(c => c.Activity.InstanceId == id).ToArray();
            Assert.Equal(new[] { ActivityState.Executing, ActivityState.Closed }, calls.Select(c => c.ActivityState));
            Assert.All(calls, c =>
            {
                Assert.Equal(c.ActivityState.ToString(), c.State);
                Assert.Equal(expected.ParentInstanceId, c.ParentInstanceId);
                Assert.Equal(expected.Depth, c.Depth);
            });
        }
    }

    [Theory]
    [InlineData(RunOutcome.Canceled)]
    [InlineData(RunOutcome.Terminated)]
    [InlineData(RunOutcome.Aborted)]
    public async Task HostStopsAnIdleWorkflowWithOneTerminalOutcome(RunOutcome outcome)
    {
        var root = new Sequence { Activities = { new WaitForSignal() } };
        var observer = new Observer();
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [observer]);
        var done = WatchEnd(app, expectAbort: outcome == RunOutcome.Aborted);
        await RunUntilIdle(app);
        switch (outcome)
        {
            case RunOutcome.Canceled: app.Cancel(Timeout); break;
            case RunOutcome.Terminated: app.Terminate("Stop", Timeout); break;
            case RunOutcome.Aborted: app.Abort("Stop"); break;
        }
        await done.WaitAsync(Timeout);

        Assert.Single(observer.Starts);
        Assert.Equal(outcome, Assert.Single(observer.Completions).Outcome);
        if (outcome == RunOutcome.Canceled)
        {
            Assert.Collection(observer.Cancellations,
                e =>
                {
                    Assert.Null(e.Parent);
                    Assert.Equal(root.Id, e.Activity.Id);
                },
                e =>
                {
                    Assert.Equal(observer.Cancellations[0].Activity.InstanceId, e.Parent?.InstanceId);
                    Assert.Equal(root.Activities[0].Id, e.Activity.Id);
                });
            Assert.Contains(observer.Calls, c => c.IsRoot && c.ActivityState == ActivityState.Canceled);
        }
        else Assert.Empty(observer.Cancellations);
    }

    [Fact]
    public async Task ResumingABookmarkInMemoryIsNotAWorkflowReload()
    {
        var root = new WaitForSignal();
        var observer = new Observer(WorkflowEvents.Lifecycle | WorkflowEvents.Bookmarks);
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [observer]);
        var done = WatchEnd(app);
        await RunUntilIdle(app);
        Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await done.WaitAsync(Timeout);

        Assert.Empty(observer.Resumes);
        Assert.Empty(observer.Scheduled);
        var bookmark = Assert.Single(observer.Bookmarks);
        Assert.Equal(WaitForSignal.BookmarkName, bookmark.BookmarkName);
        Assert.Equal(root.Id, bookmark.Owner.Id);
        Assert.Equal(app.Id, bookmark.Run.WorkflowInstanceId);
        Assert.Equal(RunOutcome.Closed, Assert.Single(observer.Completions).Outcome);
    }

    [Fact]
    public async Task NewHostResumesThePersistedInstanceWithoutStartingItAgain()
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new WaitForSignal(), new Sequence() } };
        var store = new MemoryInstanceStore();
        var before = new Observer();
        var first = new WorkflowApplication(root) { InstanceStore = store }.UseSuperExtensions(root, [before]);
        var unloaded = WatchEnd(first);
        await RunUntilIdle(first);
        first.Persist(Timeout);
        first.Unload(Timeout);
        await unloaded.WaitAsync(Timeout);

        Assert.Single(before.Starts);
        Assert.Empty(before.Completions);
        var persisted = Assert.Single(before.Persists);
        var unload = Assert.Single(before.Unloads);
        Assert.True(persisted.RecordNumber < unload.RecordNumber);
        var wait = Assert.Single(before.Scheduled, e => e.Activity.Id == root.Activities[1].Id);

        var after = new Observer();
        var second = new WorkflowApplication(root) { InstanceStore = store }.UseSuperExtensions(root, [after]);
        var done = WatchEnd(second);
        second.Load(first.Id, Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await done.WaitAsync(Timeout);

        Assert.Empty(after.Starts);
        var resume = Assert.Single(after.Resumes);
        var bookmark = Assert.Single(after.Bookmarks);
        var completed = Assert.Single(after.Completions);
        Assert.Equal(first.Id, resume.Run.WorkflowInstanceId);
        Assert.Equal(first.Id, completed.Run.WorkflowInstanceId);
        Assert.Equal(RunOutcome.Closed, completed.Outcome);
        Assert.Equal(wait.Activity.InstanceId, bookmark.Owner.InstanceId);
        var next = Assert.Single(after.Scheduled, e => e.Activity.Id == root.Activities[2].Id);
        Assert.Equal(wait.ParentInstanceId, next.ParentInstanceId);
        Assert.Null(next.Depth); // The new host never received the parent's schedule.
        Assert.Null(Assert.Single(after.Calls, c => c.IsRoot && c.ActivityState == ActivityState.Closed).Duration);
        Assert.Null(Assert.Single(after.Calls, c => c.Activity.InstanceId == wait.Activity.InstanceId).Duration);
        Assert.NotNull(Assert.Single(after.Calls, c => c.Activity.InstanceId == next.Activity.InstanceId &&
            c.ActivityState == ActivityState.Closed).Duration);
        Assert.True(unload.RecordNumber < resume.RecordNumber);
        Assert.True(resume.RecordNumber < bookmark.RecordNumber);
        Assert.True(bookmark.RecordNumber < next.RecordNumber);
        Assert.True(next.RecordNumber < completed.RecordNumber);
    }

    private static async Task RunUntilIdle(WorkflowApplication app)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
    }

    private static Task WatchEnd(WorkflowApplication app, bool expectAbort = false)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Unloaded = _ => done.TrySetResult();
        app.Aborted = e =>
        {
            if (expectAbort) done.TrySetResult();
            else done.TrySetException(e.Reason);
        };
        return done.Task;
    }

    private sealed class Observer(WorkflowEvents events = WorkflowEvents.All) : IWorkflowEventExtension
    {
        public string Name => nameof(Observer);
        public WorkflowEvents Subscriptions => events;
        public List<ExtensionExecutionContext> Calls { get; } = [];
        public List<WorkflowEvent> Starts { get; } = [];
        public List<WorkflowEvent> Persists { get; } = [];
        public List<WorkflowEvent> Unloads { get; } = [];
        public List<WorkflowEvent> Resumes { get; } = [];
        public List<RunCompletedEvent> Completions { get; } = [];
        public List<ActivityScheduledEvent> Scheduled { get; } = [];
        public List<BookmarkResumedEvent> Bookmarks { get; } = [];
        public List<CancelRequestedEvent> Cancellations { get; } = [];
        public bool AppliesTo(Activity activity) => true;
        public void OnBeforeExecute(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnAfterExecute(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnRunStarted(WorkflowEvent e) => Starts.Add(e);
        public void OnPersisted(WorkflowEvent e) => Persists.Add(e);
        public void OnUnloaded(WorkflowEvent e) => Unloads.Add(e);
        public void OnResumed(WorkflowEvent e) => Resumes.Add(e);
        public void OnRunCompleted(RunCompletedEvent e) => Completions.Add(e);
        public void OnActivityScheduled(ActivityScheduledEvent e) => Scheduled.Add(e);
        public void OnBookmarkResumed(BookmarkResumedEvent e) => Bookmarks.Add(e);
        public void OnCancelRequested(CancelRequestedEvent e) => Cancellations.Add(e);
    }

    private sealed class InstanceRecords : TrackingParticipant
    {
        public List<WorkflowInstanceRecord> Events { get; } = [];

        public InstanceRecords() => TrackingProfile = new TrackingProfile
        {
            Queries = { new WorkflowInstanceQuery { States = { "*" } } }
        };

        protected override void Track(TrackingRecord record, TimeSpan timeout) => Events.Add((WorkflowInstanceRecord)record);
    }
}

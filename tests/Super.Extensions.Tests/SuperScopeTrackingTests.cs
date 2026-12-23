using System.Activities;
using System.Activities.Statements;
using Super.TestFixtures;
using Xunit;
using Observer = Super.Extensions.Tests.WorkflowProfileTests.Observer;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Extensions.Tests;

public sealed class SuperScopeTrackingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(WorkflowEvents.None)]
    [InlineData(WorkflowEvents.Hierarchy)]
    public async Task ParallelIterationsOfTheSameDefinitionKeepTheirOwnScopeChain(WorkflowEvents events)
    {
        var timer = new ManualTimer();
        var wait = new Delay { Duration = new InArgument<TimeSpan>(c => timer.ObserveScope(c)) };
        var inner = new SuperScope { Activities = { new Sequence { Activities = { wait } } } };
        var next = new Sequence();
        var outer = new SuperScope { Activities = { inner, next } };
        var branches = new ParallelForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2 }),
            Body = new ActivityAction<int> { Handler = outer }
        };
        var outside = new Sequence();
        var root = new Parallel { Branches = { branches, outside } };
        var observer = new Observer { Events = events };
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [observer]);
        app.Extensions.Add(timer);
        var (idle, done) = Run(app);
        await idle.WaitAsync(Timeout);
        Assert.Equal(2, timer.Bookmarks.Count);
        // Resume the oldest branch while the newer one is still waiting. A stack
        // based on Executing and Closed records would associate the wrong scope.
        foreach (var bookmark in timer.Bookmarks)
            Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(bookmark, null, Timeout));
        await done.WaitAsync(Timeout);

        var waits = Calls(wait).GroupBy(c => c.Activity.InstanceId).ToArray();
        Assert.Equal(2, waits.Length);
        Assert.Equal(2, timer.Scopes.Count);
        for (int i = 0; i < waits.Length; i++)
        {
            var live = Assert.IsType<SuperScopeInfo>(timer.Scopes[i]);
            var parent = Assert.IsType<SuperScopeInfo>(live.Parent);
            Assert.Null(parent.Parent);
            Assert.Equal(new[] { ActivityState.Executing, ActivityState.Closed }, waits[i].Select(c => c.ActivityState));
            Assert.All(waits[i], call =>
            {
                Assert.Equal(live.InstanceId, call.Scope?.InstanceId);
                Assert.Equal(parent.InstanceId, call.Scope?.Parent?.InstanceId);
            });
            Assert.Contains(Calls(inner), c => c.Activity.InstanceId == live.InstanceId &&
                c.Scope?.InstanceId == parent.InstanceId);
        }
        Assert.NotEqual(timer.Scopes[0]!.InstanceId, timer.Scopes[1]!.InstanceId);
        Assert.NotEqual(timer.Scopes[0]!.Parent!.InstanceId, timer.Scopes[1]!.Parent!.InstanceId);
        Assert.Equal(Calls(outer).Select(c => c.Activity.InstanceId).Order(),
            Calls(next).Select(c => Assert.IsType<SuperScopeInfo>(c.Scope).InstanceId).Order());
        Assert.Equal(2, Calls(outside).Count());
        Assert.All(Calls(outer).Concat(Calls(outside)), c => Assert.Null(c.Scope));
        if (events == WorkflowEvents.None)
        {
            Assert.Empty(observer.Scheduled);
            Assert.All(observer.Calls, c =>
            {
                Assert.Null(c.ParentInstanceId);
                Assert.Null(c.Depth);
            });
        }
        else
        {
            Assert.All(Calls(inner), c =>
            {
                var edge = Assert.Single(observer.Scheduled, e => e.Activity.InstanceId == c.Activity.InstanceId);
                Assert.Equal(c.Scope?.InstanceId, c.ParentInstanceId);
                Assert.Equal(edge.ParentInstanceId, c.ParentInstanceId);
                Assert.Equal(edge.Depth, c.Depth);
            });
        }

        IEnumerable<ExtensionExecutionContext> Calls(Activity activity) =>
            observer.Calls.Where(c => c.Activity.Id == activity.Id);
    }

    [Fact]
    public async Task CancelingOneRunDoesNotEraseScopeInAnotherRunWithTheSameDefinition()
    {
        var wait = new WaitForSignal();
        var root = new SuperScope { Activities = { wait } };
        var first = new Observer { Events = WorkflowEvents.None };
        var second = new Observer { Events = WorkflowEvents.None };
        var canceled = new WorkflowApplication(root).UseSuperExtensions(root, [first]);
        var resumed = new WorkflowApplication(root).UseSuperExtensions(root, [second]);
        var live = new List<SuperScopeInfo?>();
        resumed.Extensions.Add((Action<ActivityContext>)(context => live.Add(SuperExtensions.ScopeForRun(context))));
        var a = Run(canceled);
        await a.Idle.WaitAsync(Timeout);
        var b = Run(resumed);
        await b.Idle.WaitAsync(Timeout);
        canceled.Cancel(Timeout);
        await a.Done.WaitAsync(Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, resumed.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await b.Done.WaitAsync(Timeout);

        var stopped = Terminal(first, canceled.Id, ActivityState.Canceled);
        var completed = Terminal(second, resumed.Id, ActivityState.Closed);
        Assert.NotSame(stopped, completed);
        Assert.Equal(2, live.Count);
        Assert.All(live, scope => Assert.Equal(completed.InstanceId, scope?.InstanceId));

        SuperScopeInfo Terminal(Observer observer, Guid workflow, ActivityState state)
        {
            var terminal = Assert.Single(observer.Calls, c => c.Activity.Id == wait.Id && c.ActivityState == state);
            Assert.Equal(workflow, terminal.WorkflowInstanceId);
            var scope = Assert.IsType<SuperScopeInfo>(terminal.Scope);
            Assert.Contains(observer.Calls, c => c.IsRoot && c.Activity.InstanceId == scope.InstanceId);
            return scope;
        }
    }

    [Fact]
    public void ReplayAfterScopeExitUsesTheOriginalScheduledInstance()
    {
        var child = new Throw { Exception = new InArgument<Exception>(_ => new InvalidOperationException()) };
        var scope = new SuperScope { Activities = { child } };
        var guarded = new TryCatch
        {
            Try = scope,
            Catches = { new Catch<InvalidOperationException> { Action = new ActivityAction<InvalidOperationException> { Handler = new Sequence() } } }
        };
        var init = new SuperInitialize();
        var root = new Sequence { Activities = { guarded, init } };
        var observer = new Observer { Events = WorkflowEvents.None };
        SuperExtensions.Register(observer);
        try { new WorkflowInvoker(root).Invoke(Timeout); }
        finally { SuperExtensions.Clear(); }

        var parent = Assert.Single(observer.Calls, c => c.Activity.Id == scope.Id && c.ActivityState == ActivityState.Executing);
        var inside = observer.Calls.Where(c => c.Activity.Id == child.Id).ToArray();
        Assert.Equal(new[] { ActivityState.Executing, ActivityState.Faulted }, inside.Select(c => c.ActivityState));
        Assert.All(inside, c => Assert.Equal(parent.Activity.InstanceId, c.Scope?.InstanceId));
        Assert.All(observer.Calls.Where(c => c.Activity.Id == init.Id), c => Assert.Null(c.Scope));
        Assert.Empty(observer.Scheduled);
    }

    private static (Task Idle, Task Done) Run(WorkflowApplication app)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => done.TrySetResult();
        app.Aborted = e =>
        {
            idle.TrySetException(e.Reason);
            done.TrySetException(e.Reason);
        };
        app.Run(Timeout);
        return (idle.Task, done.Task);
    }

    private sealed class ManualTimer : TimerExtension
    {
        internal List<SuperScopeInfo?> Scopes { get; } = [];
        internal List<Bookmark> Bookmarks { get; } = [];

        public TimeSpan ObserveScope(ActivityContext context)
        {
            Scopes.Add(SuperExtensions.ScopeForRun(context));
            return TimeSpan.FromMinutes(1);
        }

        protected override void OnRegisterTimer(TimeSpan timeout, Bookmark bookmark) => Bookmarks.Add(bookmark);
        protected override void OnCancelTimer(Bookmark bookmark) { }
    }
}

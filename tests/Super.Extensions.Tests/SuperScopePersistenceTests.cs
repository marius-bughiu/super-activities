using System.Activities;
using System.Activities.Statements;
using Super.TestFixtures;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SuperScopePersistenceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly MemoryInstanceStore _store = new();

    [Fact]
    public async Task DeniedChildIdSurvivesPersistenceInsideATypedCatch()
    {
        var write = new WriteMessage { Message = "blocked" };
        var caught = new DelegateInArgument<SuperPolicyViolationException>();
        var before = new ReadDenial { Error = new(caught) };
        var after = new ReadDenial { Error = new(caught) };
        var root = new TryCatch
        {
            Try = new SuperScope { Activities = { write } },
            Catches =
            {
                new Catch<SuperPolicyViolationException>
                {
                    Action = new ActivityAction<SuperPolicyViolationException>
                    {
                        Argument = caught,
                        Handler = new Sequence { Activities = { before, new WaitForSignal(), after } }
                    }
                }
            }
        };
        WorkflowApplication Host() => new WorkflowApplication(root) { InstanceStore = _store }
            .UseSuperExtensions(root, [new SuperScopeTests.DenyWrites()]);
        var first = Host();
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloaded = WatchUnload(first, idle);
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        Assert.Equal(write.Id, before.Denial?.ChildId);
        Assert.Null(after.Denial);
        first.Unload(Timeout);
        await unloaded.WaitAsync(Timeout);

        var second = Host();
        var finished = WatchUnload(second);
        second.Load(first.Id, Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        Assert.Equal(ActivityInstanceState.Closed, await finished.WaitAsync(Timeout));
        Assert.NotSame(before.Denial, after.Denial);
        Assert.Equal(write.Id, after.Denial?.ChildId);
        Assert.Equal(before.Denial!.Message, after.Denial!.Message);
    }

    private sealed class ReadDenial : CodeActivity
    {
        public InArgument<SuperPolicyViolationException> Error { get; set; } = new();
        internal SuperPolicyViolationException? Denial { get; private set; }
        protected override void Execute(CodeActivityContext context) => Denial = Error.Get(context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedScopesSurviveUnloadAndResumeWithTheNewHost(bool allow)
    {
        var wait = new WaitForSignal();
        var innerNext = new Sequence();
        var outerNext = new Sequence();
        var inner = new SuperScope { DisplayName = "Same", Activities = { wait, innerNext } };
        var container = new Sequence { Activities = { inner } };
        var root = new SuperScope { DisplayName = "Same", Activities = { container, outerNext } };
        var before = allow ? new Recorder() : null;
        var observations = new List<SuperScopeInfo?>();
        var first = Create(root, before, observations);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloaded = WatchUnload(first, idle);
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        first.Persist(Timeout);
        first.Unload(Timeout);
        await unloaded.WaitAsync(Timeout);

        var original = Assert.IsType<SuperScopeInfo>(Assert.Single(observations));
        var outer = Assert.IsType<SuperScopeInfo>(original.Parent);
        Assert.NotEqual(outer.InstanceId, original.InstanceId);
        Assert.Null(outer.Parent);

        var after = allow ? new Recorder() : null;
        var resumed = await ReloadAndResume(root, first.Id, after);
        Assert.NotSame(original, resumed);
        Assert.Equal(original.InstanceId, resumed.InstanceId);
        Assert.Equal(outer.InstanceId, resumed.Parent?.InstanceId);
        Assert.Null(resumed.Parent?.Parent);
        if (allow)
        {
            // The new host checks only the remaining children, each in its own enclosing scope.
            Assert.Equal([(container.Id, outer.InstanceId), (wait.Id, original.InstanceId)], before!.Checks);
            Assert.Equal([(innerNext.Id, original.InstanceId), (outerNext.Id, outer.InstanceId)], after!.Checks);
        }
    }

    [Fact]
    public async Task OnlyTheWrappedAttemptBlocksPersistenceWithinTheScope()
    {
        var wrapped = new WaitForSignal();
        var allowed = new WaitForSignal();
        var root = new SuperScope { Activities = { wrapped, allowed } };
        var recorder = new Recorder(wrapped);
        var observations = new List<SuperScopeInfo?>();
        var first = Create(root, recorder, observations);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloaded = WatchUnload(first, idle);
        // Ask WF to unload at the first safe idle point. Only the second bookmark qualifies.
        var persistable = new List<int>();
        first.PersistableIdle = _ =>
        {
            persistable.Add(recorder.Outcomes.Count);
            return PersistableIdleAction.Unload;
        };
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        Assert.Empty(recorder.Outcomes);
        Assert.Equal(BookmarkResumptionResult.Success, first.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await unloaded.WaitAsync(Timeout);

        Assert.Equal([1], persistable);
        Assert.Equal([SuperScopeOutcome.Closed], recorder.Outcomes);
        // The wrapped bookmark was created and resumed, then the allowed bookmark was created.
        Assert.Equal(3, observations.Count);
        var scope = Assert.IsType<SuperScopeInfo>(observations[0]);
        Assert.All(observations, item => Assert.Equal(scope.InstanceId, item?.InstanceId));
        Assert.Equal([(wrapped.Id, scope.InstanceId), (allowed.Id, scope.InstanceId)], recorder.Checks);
        var resumed = await ReloadAndResume(root, first.Id, new Recorder());
        Assert.Equal(scope.InstanceId, resumed.InstanceId);
        Assert.Single(recorder.Outcomes);
    }

    private WorkflowApplication Create(Activity root, Recorder? interceptor, List<SuperScopeInfo?> observations)
    {
        var app = new WorkflowApplication(root) { InstanceStore = _store };
        app.Extensions.Add(new Action<ActivityContext>(context => observations.Add(SuperExtensions.ScopeForRun(context))));
        if (interceptor != null) app.UseSuperExtensions(root, [interceptor]);
        return app;
    }

    private async Task<SuperScopeInfo> ReloadAndResume(Activity root, Guid id, Recorder? interceptor)
    {
        var observations = new List<SuperScopeInfo?>();
        var second = Create(root, interceptor, observations);
        var finished = WatchUnload(second);
        second.Load(id, Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        Assert.Equal(ActivityInstanceState.Closed, await finished.WaitAsync(Timeout));
        return Assert.IsType<SuperScopeInfo>(Assert.Single(observations));
    }

    private static Task<ActivityInstanceState> WatchUnload(WorkflowApplication app, TaskCompletionSource? idle = null)
    {
        var released = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = ActivityInstanceState.Executing;
        app.Idle = _ => idle?.TrySetResult();
        app.Completed = e => state = e.CompletionState;
        app.Unloaded = _ => released.TrySetResult(state);
        app.Aborted = e =>
        {
            idle?.TrySetException(e.Reason);
            released.TrySetException(e.Reason);
        };
        return released.Task;
    }

    private sealed class Recorder(Activity? wrap = null) : ISuperScopeInterceptor
    {
        public string Name => nameof(Recorder);
        internal List<(string Child, string Scope)> Checks { get; } = [];
        internal List<SuperScopeOutcome> Outcomes { get; } = [];

        public SuperScopeDecision BeforeSchedule(SuperScopeContext context)
        {
            Checks.Add((context.ChildId, context.Scope.InstanceId));
            if (context.ChildId != wrap?.Id) return SuperScopeDecision.Allow;
            return SuperScopeDecision.Wrap(result =>
            {
                Outcomes.Add(result.Outcome);
                return SuperScopeAction.Continue;
            });
        }
    }
}

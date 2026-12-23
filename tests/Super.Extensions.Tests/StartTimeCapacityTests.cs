using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class StartTimeCapacityTests
{
    [Fact]
    public void TenThousandSequentialIterationsKeepOnlyLiveStartTimes()
    {
        const int iterations = 10_000;
        var root = new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(1, iterations)),
            Body = new ActivityAction<int> { Handler = new Sequence() }
        };
        var observer = new Counter();
        var dispatcher = new ExtensionDispatchTrackingParticipant(root, false, ExtensionRegistry.ForHost([observer]));
        observer.Timings = dispatcher.Timings;
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        invoker.Invoke(TimeSpan.FromSeconds(60));

        Assert.Equal(iterations, observer.TimedBodies);
        Assert.Equal(2, observer.Peak);
        Assert.Equal(0, observer.ActiveAtRootClose);
        Assert.Equal(0, dispatcher.Timings.Count);
    }

    [Fact]
    public void FullMapPreservesExistingStartsWarnsOnceAndReusesFreedSlots()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using var scope = new RuntimeScope(runtime);
        var starts = new ActivityTimings();
        var now = DateTime.UtcNow;
        for (int i = 0; i < ActivityTimings.Capacity; i++)
            starts.Observe(i.ToString(), ActivityStates.Executing, now);
        starts.Observe("0", ActivityStates.Executing, now.AddSeconds(1));
        starts.Observe("overflow", ActivityStates.Executing, now);
        starts.Observe("another", ActivityStates.Executing, now);
        Assert.Equal(ActivityTimings.Capacity, starts.Count);
        Assert.Single(((RecordingExecutorRuntime)runtime).Messages, m => m.Contains("start times"));
        Assert.Null(starts.Observe("overflow", ActivityStates.Closed, now));
        Assert.Equal(TimeSpan.FromSeconds(2), starts.Observe("0", ActivityStates.Faulted, now.AddSeconds(2)));
        starts.Observe("next", ActivityStates.Executing, now);
        Assert.Equal(TimeSpan.Zero, starts.Observe("next", ActivityStates.Canceled, now));
        starts.Clear();
        Assert.Equal(0, starts.Count);
    }

    [Fact]
    public void OnlyACompleteListOfStartsShowsThatAnActivityNeverRan()
    {
        var starts = new ActivityTimings();
        var now = DateTime.UtcNow;
        bool Unstarted(string state = ActivityStates.Canceled) => starts.NeverRan("unstarted", state);
        // The dispatcher has not seen the workflow start, so it can have missed any other start as well.
        Assert.False(Unstarted());

        starts.Begin();
        starts.Observe("running", ActivityStates.Executing, now);
        Assert.False(starts.NeverRan("running", ActivityStates.Canceled));
        Assert.True(Unstarted());
        Assert.True(Unstarted(ActivityStates.Faulted));
        Assert.False(Unstarted(ActivityStates.Closed));
        starts.LoseStarts();
        Assert.False(Unstarted());

        starts.Begin();
        Assert.True(Unstarted());
        starts.Clear();
        Assert.False(Unstarted());

        starts.Begin();
        for (int i = 0; i < ActivityTimings.Capacity; i++) starts.Observe(i.ToString(), ActivityStates.Executing, now);
        Assert.True(Unstarted());
        starts.Observe("overflow", ActivityStates.Executing, now);
        Assert.False(Unstarted());
        Assert.False(starts.NeverRan("overflow", ActivityStates.Faulted));
    }

    [Fact]
    public void MissingOrReversedTimesNeverInventADuration()
    {
        var starts = new ActivityTimings();
        var now = DateTime.UtcNow;
        Assert.Null(starts.Observe("a", ActivityStates.Closed, now));
        Assert.Null(starts.Observe("a", ActivityStates.Executing, now));
        Assert.Null(starts.Observe("a", ActivityStates.Closed, now.AddTicks(-1)));
        Assert.Equal(0, starts.Count);
        Assert.Null(starts.Observe("a", ActivityStates.Closed, now.AddSeconds(5)));
    }

    private sealed class Counter : IActivityExtension
    {
        internal ActivityTimings Timings { private get; set; } = null!;
        public int TimedBodies { get; private set; }
        public int Peak { get; private set; }
        public int ActiveAtRootClose { get; private set; } = -1;
        public string Name => nameof(Counter);
        public bool AppliesTo(Activity activity) => activity is Sequence or ForEach<int>;
        public void OnActivityStarted(ExtensionExecutionContext context) => Peak = Math.Max(Peak, Timings.Count);
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            if (context.IsRoot) ActiveAtRootClose = Timings.Count;
            else if (context.Duration != null) TimedBodies++;
        }
    }
}

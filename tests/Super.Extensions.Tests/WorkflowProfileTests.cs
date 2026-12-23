using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Activities.XamlIntegration;
using System.Reflection;
using Super.Extensions.Tests;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

[assembly: Super.Extensions.SuperExtension(typeof(WorkflowProfileTests.Observer))]

namespace Super.Extensions.Tests;

public sealed class WorkflowProfileTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void StudioFixtureLoadsCombinedLiteralCategories()
    {
        var root = ActivityXamlServices.Load(Path.Combine(AppContext.BaseDirectory, "AnalyzerFixtures", "First.xaml"));
        var sequence = Assert.IsType<Sequence>(Assert.Single(WorkflowInspectionServices.GetActivities(root)));
        var init = Assert.IsType<SuperInitialize>(sequence.Activities[0]);
        Assert.Equal(WorkflowEvents.Lifecycle | WorkflowEvents.Hierarchy, init.AdditionalEvents);
        new WorkflowInvoker(root).Invoke(Timeout);
    }

    [Fact]
    public void OnlyRequestedKindsAndInternalCleanupAreInTheProfile()
    {
        foreach (var kinds in Enumerable.Range(0, 32).Select(value => (WorkflowEvents)value))
        {
            var observer = new Observer { Events = kinds };
            var dispatcher = new ExtensionDispatchTrackingParticipant(new Sequence(), false, ExtensionRegistry.ForHost([observer]));
            var profile = dispatcher.TrackingProfile;
            Assert.Equal(ImplementationVisibility.All, profile.ImplementationVisibility);
            var queries = profile.Queries;
            var state = Assert.Single(queries.OfType<ActivityStateQuery>());
            Assert.Empty(state.Variables);
            Assert.Empty(state.Arguments);
            Assert.Equal(kinds.HasFlag(WorkflowEvents.Hierarchy), queries.OfType<ActivityScheduledQuery>().Any());
            Assert.Equal(kinds.HasFlag(WorkflowEvents.Cancellation), queries.OfType<CancelRequestedQuery>().Any());
            Assert.Equal(kinds.HasFlag(WorkflowEvents.Faults), queries.OfType<FaultPropagationQuery>().Any());
            Assert.Equal(kinds.HasFlag(WorkflowEvents.Bookmarks), queries.OfType<BookmarkResumptionQuery>().Any());
            var states = Assert.Single(queries.OfType<WorkflowInstanceQuery>()).States;
            Assert.Contains(WorkflowInstanceStates.Completed, states);
            Assert.Contains(WorkflowInstanceStates.Terminated, states);
            Assert.Contains(WorkflowInstanceStates.Canceled, states);
            Assert.Contains(WorkflowInstanceStates.Aborted, states);
            Assert.Equal(kinds.HasFlag(WorkflowEvents.Lifecycle), states.Contains(WorkflowInstanceStates.Started));
            Assert.Contains(WorkflowInstanceStates.UnhandledException, states);
            Assert.DoesNotContain("*", states);
            Assert.DoesNotContain(WorkflowInstanceStates.Idle, states);
            Assert.Empty(queries.OfType<CustomTrackingQuery>());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorkflowEndCleansUpASubtreeWithoutLifecycleSubscriptions(bool fault)
    {
        var tracked = new Sequence();
        var root = new Sequence { Activities = { tracked } };
        if (fault) root.Activities.Add(new Fail());
        var observer = new Observer { Events = WorkflowEvents.None };
        var registry = new ExtensionRegistry.Builder([]);
        registry.AddOwned(observer);
        var dispatcher = new ExtensionDispatchTrackingParticipant(tracked, false, registry.Seal());
        // Simulate a missing close record. Only the workflow outcome can reclaim this entry.
        dispatcher.Timings.Observe("orphan", ActivityStates.Executing, DateTime.UtcNow);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        if (fault) Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Timeout));
        else invoker.Invoke(Timeout);

        Assert.Equal(2, observer.Calls.Count);
        Assert.Empty(observer.Starts);
        Assert.Empty(observer.Ends);
        Assert.Equal(0, dispatcher.Timings.Count);
        Assert.True(observer.Disposed);
    }

    [Fact]
    public void ReusingADefinitionNeverReusesAnotherHostsSubscriptionsOrCapture()
    {
        var root = new Sequence
        {
            Activities = { new Composite(), new WriteMessage { Message = "Hello", DisplayName = "Input" } }
        };
        Observer Run(bool capture, WorkflowEvents events)
        {
            var observer = new Observer { Events = events };
            new WorkflowInvoker(root).UseSuperExtensions(root, [observer], capture).Invoke(Timeout);
            return observer;
        }

        var plain = Run(false, WorkflowEvents.None);
        var capture = Run(true, WorkflowEvents.None);
        var detailed = Run(false, WorkflowEvents.Hierarchy | WorkflowEvents.Lifecycle);
        var again = Run(false, WorkflowEvents.None);
        Assert.Contains(plain.Calls, c => c.Activity.Name == "Implementation");
        Assert.All(new[] { capture, detailed, again }, run =>
            Assert.Equal(plain.Calls.Select(IdAndState), run.Calls.Select(IdAndState)));
        Assert.Equal("Hello", capture.Calls.Single(c => c.Activity.Name == "Input" && c.State == "Closed").Arguments["Message"]);
        Assert.All(plain.Calls.Concat(detailed.Calls).Concat(again.Calls), c => Assert.Empty(c.Arguments));
        Assert.Single(detailed.Starts);
        Assert.Single(detailed.Ends);
        Assert.NotEmpty(detailed.Scheduled);
        Assert.Empty(again.Scheduled);
        Assert.Empty(again.Starts);
        Assert.Empty(again.Ends);

        static (string, string) IdAndState(ExtensionExecutionContext c) => (c.Activity.Id, c.State);
    }

    [Fact]
    public void OneListenersFailureOrSubscriptionCannotAffectOtherListeners()
    {
        var tracking = new Observer { Name = "Hierarchy", Events = WorkflowEvents.Hierarchy };
        var broken = new Observer { Name = "Broken", ThrowOnSchedule = true };
        var faultyGetter = new Observer { Name = "Unreadable", ThrowOnSubscribe = true };
        var other = new Observer { Name = "Other", Events = WorkflowEvents.Lifecycle };
        var root = new Sequence { Activities = { new Sequence(), new Sequence() } };
        var registry = ExtensionRegistry.ForHost([broken, faultyGetter, tracking, other]);
        var messages = new List<string>();
        var tracker = new ExtensionFailureTracker(threshold: 1, log: (message, _) => messages.Add(message));
        var dispatcher = new ExtensionDispatchTrackingParticipant(root, false, tracker, supplied: registry);
        var host = new WorkflowInvoker(root);
        host.Extensions.Add(dispatcher);
        host.Invoke(Timeout);

        Assert.True(tracker.IsDisabled(broken));
        Assert.Contains(messages, message => message.Contains("OnActivityScheduled"));
        Assert.DoesNotContain(messages, message => message.Contains("observer detail"));
        Assert.Single(broken.Scheduled);
        Assert.Empty(broken.Ends);
        Assert.Empty(faultyGetter.Scheduled);
        Assert.Empty(faultyGetter.Starts);
        Assert.Equal(6, faultyGetter.Calls.Count);
        Assert.Equal(3, tracking.Scheduled.Count);
        Assert.Empty(tracking.Ends);
        Assert.Empty(other.Scheduled);
        Assert.Single(other.Starts);
        Assert.Single(other.Ends);
    }

    [Theory]
    [InlineData(WorkflowEvents.All, false)]
    [InlineData(WorkflowEvents.None, false)]
    // Link Trace From Item collects two of these events for the trace. No other listener gets them.
    [InlineData(WorkflowEvents.None, true)]
    public void DiscoveryReplaysOnlyDeclaredRecordsWithBoundIdentity(WorkflowEvents events, bool link)
    {
        var project = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(project.FullName, "project.json"),
                """{"dependencies":{"Super.Extensions.Tests":"1"}}""");
            var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var robot = (RecordingExecutorRuntime)host;
            robot.JobInformation = FakeJobInformation.Create(project.FullName);
            robot.Settings = new DictionarySettingsReader(new Dictionary<string, object>
            {
                [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(Observer).FullName!
            });
            var probe = new Probe();
            var root = new Sequence
            {
                Activities =
                {
                    new TryCatch
                    {
                        Try = new TryCatch
                        {
                            Try = new Fail(),
                            Catches = { new Catch<ArgumentException> { Action = new ActivityAction<ArgumentException> { Handler = new Sequence() } } }
                        },
                        Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = new Sequence() } } }
                    },
                    new SuperInitialize { AdditionalEvents = events, FolderName = "Test folder" },
                    new SuperInitialize(),
                    probe
                }
            };
            if (link) root.Activities.Add(new LinkTraceFromItem { SpecificContent = new(_ => new Dictionary<string, object>()) });
            var invoker = new WorkflowInvoker(root);
            var raw = new FaultRecords();
            invoker.Extensions.Add(raw);
            invoker.Extensions.Add(host);
            invoker.Invoke(Timeout);

            var observer = Assert.IsType<Observer>(probe.Extension);
            Assert.True(observer.Disposed);
            Assert.Contains(observer.Calls, c => c.IsRoot && c.ActivityState == ActivityState.Executing);
            if (events == WorkflowEvents.None)
            {
                Assert.Single(robot.Messages, m => m.Contains("profile lacks"));
                Assert.Empty(observer.Faults);
                Assert.Empty(observer.Scheduled);
                Assert.Empty(observer.Starts);
                Assert.Empty(observer.Ends);
                return;
            }
            Assert.DoesNotContain(robot.Messages, m => m.Contains("profile lacks"));
            var start = Assert.Single(observer.Starts);
            Assert.Equal("Test folder", start.Run.FolderName);
            Assert.Equal(root.Id, observer.Scheduled[0].Activity.Id);
            var fault = Assert.Single(observer.Faults);
            // The inner catch declines the fault before Super Initialize. The outer one handles it.
            Assert.Equal(2, raw.Propagations.Count);
            Assert.Equal(raw.Propagations[0].RecordNumber, fault.FirstPropagationRecordNumber);
            Assert.Equal(raw.Propagations[0].EventTime, fault.EventTime);
            var decision = Assert.Single(raw.Closures, r => r.Activity.Id == root.Activities[0].Id);
            Assert.Equal(decision.RecordNumber, fault.RecordNumber);
            Assert.Equal(decision.EventTime, fault.DecisionTime);
            Assert.Same(start.Run, fault.Run);
            Assert.Null(fault.Exception.Message);
            Assert.True(fault.Handled);
            Assert.Equal(RunOutcome.Closed, Assert.Single(observer.Ends).Outcome);
        }
        finally { project.Delete(recursive: true); }
    }

    private sealed class FaultRecords : TrackingParticipant
    {
        internal List<FaultPropagationRecord> Propagations { get; } = [];
        internal List<ActivityStateRecord> Closures { get; } = [];
        public FaultRecords() => TrackingProfile = new TrackingProfile
        {
            ImplementationVisibility = ImplementationVisibility.All,
            Queries = { new FaultPropagationQuery(), new ActivityStateQuery { States = { ActivityStates.Closed } } }
        };
        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is FaultPropagationRecord fault) Propagations.Add(fault);
            if (record is ActivityStateRecord state) Closures.Add(state);
        }
    }

    private sealed class Composite : Activity
    {
        public Composite() => Implementation = () => new Sequence { DisplayName = "Implementation" };
    }

    private sealed class Fail : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => throw new InvalidOperationException("Before binding");
    }

    private sealed class Probe : CodeActivity
    {
        internal IActivityExtension? Extension { get; private set; }
        protected override void Execute(CodeActivityContext context) => Extension = SuperExtensions.ForRun(context).Single();
    }

    public sealed class Observer : IWorkflowEventExtension, IDisposable
    {
        public string Name { get; init; } = nameof(Observer);
        public bool Disposed { get; private set; }
        public bool ThrowOnSchedule { get; init; }
        public bool ThrowOnSubscribe { get; init; }
        public WorkflowEvents Events { get; init; } = WorkflowEvents.All;
        public WorkflowEvents Subscriptions => ThrowOnSubscribe ? throw new InvalidOperationException() : Events;
        public List<ExtensionExecutionContext> Calls { get; } = [];
        public List<WorkflowEvent> Starts { get; } = [];
        public List<RunCompletedEvent> Ends { get; } = [];
        public List<ActivityScheduledEvent> Scheduled { get; } = [];
        public List<ActivityFaultEvent> Faults { get; } = [];
        public bool AppliesTo(Activity activity) => true;
        public void OnBeforeExecute(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnAfterExecute(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnRunStarted(WorkflowEvent e) => Starts.Add(e);
        public void OnRunCompleted(RunCompletedEvent e)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            Ends.Add(e);
        }
        public void OnActivityFaulted(ActivityFaultEvent e) => Faults.Add(e);
        public void OnActivityScheduled(ActivityScheduledEvent e)
        {
            Scheduled.Add(e);
            if (ThrowOnSchedule) throw new InvalidOperationException("observer detail");
        }
        public void Dispose() => Disposed = true;
    }
}

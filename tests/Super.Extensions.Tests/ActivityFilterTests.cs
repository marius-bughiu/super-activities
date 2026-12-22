using System.Activities;
using System.Activities.Statements;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class ActivityFilterTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void RepeatedDefinitionsReusePositiveAndNegativeAnswersWithinOneInvocationOnly()
    {
        var first = new Sequence();
        var second = new Sequence();
        var body = new Sequence { Activities = { first, second } };
        var root = Loop(body);
        var selected = first;
        var checkedSteps = new List<Activity>();
        var calls = new List<string>();
        var filter = new StaticFilter("select", activity =>
        {
            if (activity == first || activity == second) checkedSteps.Add(activity);
            return activity == selected;
        }, context => calls.Add(context.Activity.Id));
        var host = new WorkflowInvoker(root).UseSuperExtensions(root, [filter]);

        host.Invoke(Timeout);
        selected = second;
        host.Invoke(Timeout);

        Assert.Equal([first, second, first, second], checkedSteps);
        Assert.Equal(Enumerable.Repeat(first.Id, 6).Concat(Enumerable.Repeat(second.Id, 6)), calls);
    }

    [Fact]
    public void SuperInitializeRebuildsTheHostSelectionWhenBindingTheProject()
    {
        // The idle interval flushes the root's start before the first Super Initialize.
        var root = new Sequence
        {
            Activities = { new Delay { Duration = TimeSpan.FromMilliseconds(20) }, new SuperInitialize() }
        };
        var job = JobRuntime.Create(ExecutorFeatureKeys.Settings);
        job.Settings = new DictionarySettingsReader(new());
        var checks = new List<bool>();
        var calls = new List<string>();
        var filter = new StaticFilter("root", activity =>
        {
            if (activity != root) return false;
            bool bound = ReferenceEquals((SuperExtensions.CurrentSettings as RunConfiguration)?.Project, job.Settings);
            checks.Add(bound);
            return bound;
        }, context => calls.Add(context.State));
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [filter]);
        invoker.Extensions.Add(job.Executor);
        invoker.Invoke(Timeout);

        Assert.Equal([false, true], checks);
        Assert.Equal(["Closed"], calls);
    }

    [Fact]
    public void DynamicFiltersStillRunForEveryRecordInRegistrationOrder()
    {
        var root = new Sequence();
        var calls = new List<string>();
        int checks = 0;
        var first = new StaticFilter("first", _ => true, c => calls.Add($"first {c.State}"));
        var hidden = new StaticFilter("hidden", _ => false, _ => calls.Add("hidden"));
        var dynamicFilter = new Observer("dynamic", _ => ++checks == 2, c => calls.Add($"dynamic {c.State}"));
        var last = new StaticFilter("last", _ => true, c => calls.Add($"last {c.State}"));
        new WorkflowInvoker(root).UseSuperExtensions(root, [first, hidden, dynamicFilter, last]).Invoke(Timeout);

        Assert.Equal(2, checks);
        Assert.Equal(["first Executing", "last Executing", "first Closed", "dynamic Closed", "last Closed"], calls);
    }

    [Fact]
    public void FailedCheckRetriesWithoutInvalidatingOtherMatchesOrHidingTheFailure()
    {
        var body = new Sequence();
        var root = Loop(body);
        int checks = 0, calls = 0, peerChecks = 0, peerCalls = 0;
        var faulty = new StaticFilter("faulty", activity =>
        {
            if (activity != body) return false;
            if (++checks == 1) throw new InvalidOperationException();
            return true;
        }, _ => calls++);
        var peer = new StaticFilter("peer", activity =>
        {
            if (activity != body) return false;
            peerChecks++;
            return true;
        }, _ => peerCalls++);
        var failures = Invoke(root, [faulty, peer]);

        Assert.Equal(2, checks);
        Assert.Equal(5, calls);
        Assert.Equal(1, peerChecks);
        Assert.Equal(6, peerCalls);
        Assert.Equal(new ExtensionHealth("faulty", 1, 0, false), Assert.Single(failures.Snapshot()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BreakerDisablesBothUnresolvedAndCachedMatches(bool failFilter)
    {
        var body = new Sequence();
        var root = Loop(body);
        int checks = 0, calls = 0;
        var faulty = new StaticFilter("faulty", activity =>
        {
            if (activity != body) return false;
            checks++;
            if (failFilter) throw new InvalidOperationException();
            return true;
        }, context =>
        {
            if (context.State != "Closed") return;
            calls++;
            throw new InvalidOperationException();
        });
        var failures = Invoke(root, [faulty]);

        Assert.Equal(failFilter ? 2 : 1, checks);
        Assert.Equal(failFilter ? 0 : 2, calls);
        Assert.Equal(new ExtensionHealth("faulty", 2, 2, true), Assert.Single(failures.Snapshot()));
    }

    private static ExtensionFailureTracker Invoke(Activity root, IActivityExtension[] extensions)
    {
        var failures = new ExtensionFailureTracker(threshold: 2);
        var dispatcher = new ExtensionDispatchTrackingParticipant(root, false, failures,
            supplied: ExtensionRegistry.ForHost(extensions));
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        invoker.Invoke(Timeout);
        Assert.Equal(0, failures.DispatcherFailures);
        return failures;
    }

    private static Activity Loop(Activity body) => new ForEach<int>
    {
        Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2, 3 }),
        Body = new ActivityAction<int> { Handler = body }
    };

    private class Observer(string name, Func<Activity, bool> applies, Action<ExtensionExecutionContext> call)
        : IActivityExtension
    {
        public string Name => name;
        public bool AppliesTo(Activity activity) => applies(activity);
        public void OnActivityStarted(ExtensionExecutionContext context) => call(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => call(context);
    }

    private sealed class StaticFilter(string name, Func<Activity, bool> applies, Action<ExtensionExecutionContext> call)
        : Observer(name, applies, call), IStaticActivityFilter;
}

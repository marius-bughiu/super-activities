using System.Activities;
using System.Activities.Statements;
using System.Runtime.Loader;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class WorkflowGoldenTests
{
    [Fact]
    public void ChildBindsToHostTypesEvenWithAnotherCopyLoaded()
    {
        var plugin = new AssemblyLoadContext("alternate-workflow-copy", isCollectible: true);
        try
        {
            var duplicate = plugin.LoadFromAssemblyPath(typeof(TrackEvent).Assembly.Location);
            Assert.NotSame(typeof(TrackEvent).Assembly, duplicate);
            var child = WorkflowTestHost.Load("Child");
            var sequence = Assert.IsType<Sequence>(Assert.Single(WorkflowInspectionServices.GetActivities(child)));
            var checkpoint = Assert.IsType<TrackEvent>(Assert.Single(sequence.Activities));
            Assert.IsType<InArgument<int>>(checkpoint.EventProperties["ItemCount"]);
        }
        finally
        {
            plugin.Unload();
        }
    }

    [Theory]
    [InlineData("CSharpParallel", "CSharp 42")]
    [InlineData("VisualBasicCatch", "VB 42")]
    [InlineData("Child", "Child ran | ItemCount=42")]
    public async Task DiscoversProjectSettingsAndExportsInExecutionOrder(string name, string expected)
    {
        // The shipping exporter now consumes the standalone sink contract. Keep the
        // pre-split wire fixtures unchanged, including timing and dimension checks.
        Assert.Contains(typeof(TelemetryDelivery).Assembly.GetReferencedAssemblies(),
            reference => reference.Name == "Super.Extensions.Abstractions");
        var root = WorkflowTestHost.Load(name);
        // Model a non-isolated invocation by composing the loaded child into the same definition.
        if (name == "Child")
            root = new Sequence { DisplayName = "Parent", Activities = { new SuperInitialize(), root } };
        await using var host = new WorkflowTestHost();
        var app = host.Create(root, out var completed);
        app.Run(WorkflowTestHost.Timeout);
        await completed.WaitAsync(WorkflowTestHost.Timeout);
        var (events, operations) = await host.Events(app.Id);
        Assert.Single(host.Robot.Log, m => m.Message.Contains("extension inventory") && m.Message.Contains("AppInsightsActivityExtension"));
        Assert.Contains("Event | " + expected, events);
        Assert.Single(operations.Distinct());
        Match(name, events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReloadKeepsTheWorkflowIdAndBindsTheNewRobotWithoutRepeatingInitialization(bool enabledAfterLoad)
    {
        var store = new MemoryInstanceStore();
        await using var originalHost = new WorkflowTestHost();
        var timeout = WorkflowTestHost.Timeout;
        var first = originalHost.Create(WorkflowTestHost.Load("Resume"), out var firstCompleted);
        first.InstanceStore = store;
        var unloaded = WatchUnload(first);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Idle = _ => idle.TrySetResult();
        AppInsightsActivityExtension? original = null;
        RunContext? originalRun = null;
        first.Extensions.Add(new Action<ActivityContext>(context =>
        {
            original = SuperExtensions.ForRun(context).OfType<AppInsightsActivityExtension>().Single();
            originalRun = SuperExtensions.ContextForRun(context);
        }));
        var id = first.Id;
        first.Run(timeout);
        var transition = await Task.WhenAny(idle.Task, firstCompleted).WaitAsync(timeout);
        await transition;
        Assert.Same(idle.Task, transition);
        Assert.NotNull(original);
        Assert.NotNull(originalRun);
        first.Persist(timeout);
        first.Unload(timeout);
        await unloaded.WaitAsync(timeout);

        // Unloading must release the first exporter and flush without a root completion or a manual Dispose.
        var (before, started) = await originalHost.Events(id);
        Assert.Contains("Event | Started", before);
        Assert.Equal(originalRun.TraceId, Assert.Single(started));
        AssertProviderDiscovery(originalHost, "initial");

        // The workflow definition, Robot, listener, connection key and settings are all fresh.
        await using var newHost = new WorkflowTestHost(enabledAfterLoad, automaticEventName: "Resumed step");
        var second = newHost.Create(WorkflowTestHost.Load("Resume"), out var completed);
        second.InstanceStore = store;
        var saved = WatchUnload(second);
        AppInsightsActivityExtension? resumed = null;
        RunContext? resumedRun = null;
        second.Extensions.Add(new Action<ActivityContext>(context =>
        {
            // This bookmark callback comes before the next Track Event or any other activity body.
            resumed = SuperExtensions.ForRun(context).OfType<AppInsightsActivityExtension>().SingleOrDefault();
            resumedRun = SuperExtensions.ContextForRun(context);
        }));
        second.Load(id, timeout);
        Assert.Equal(id, second.Id);
        // Discovery must already have happened, before the resumed workflow calls any Super API.
        AssertProviderDiscovery(newHost, "reload");
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, timeout));
        await completed.WaitAsync(timeout);
        await saved.WaitAsync(timeout);
        Assert.NotNull(resumed);
        Assert.NotSame(original, resumed);
        Assert.NotNull(resumedRun);
        Assert.Equal(id, resumedRun.WorkflowInstanceId);
        // Another Robot and another job key, but still the trace and the next part of the same run.
        Assert.Equal(originalRun.TraceId, resumedRun.TraceId);
        Assert.Equal((2, originalRun.SegmentId), (resumedRun.Segment, resumedRun.PreviousSegmentId));
        AssertProviderDiscovery(newHost, "reload");
        var (after, operations) = await newHost.Events(id, expectDisabledWarning: !enabledAfterLoad);
        if (enabledAfterLoad)
        {
            Assert.Equal(resumedRun.TraceId, Assert.Single(operations));
            Match("Resume", [.. before, .. after]);
        }
        else Assert.Empty(after);
    }

    private static void AssertProviderDiscovery(WorkflowTestHost host, string binding)
    {
        Assert.Single(host.Robot.Log, m => m.Message.Contains("extension inventory") && m.Message.Contains("AppInsightsActivityExtension"));
        var attached = Assert.Single(host.Robot.Log, m => m.Message.Contains("path=Provider"));
        Assert.Contains("binding=" + binding, attached.Message);
    }

    // The final persistence command can fail after WorkflowApplication.Completed fires.
    private static Task WatchUnload(WorkflowApplication app)
    {
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Unloaded = _ => unloaded.TrySetResult();
        var abort = app.Aborted;
        app.Aborted = e =>
        {
            abort(e);
            unloaded.TrySetException(e.Reason);
        };
        return unloaded.Task;
    }

    [Fact]
    public async Task DisabledDiscoveryWarnsOnceForBothTrackEventsAndDoesNotExport()
    {
        var root = WorkflowTestHost.Load("CSharpParallel");
        await using var host = new WorkflowTestHost(enabled: false);
        var app = host.Create(root, out var completed);
        app.Run(WorkflowTestHost.Timeout);
        await completed.WaitAsync(WorkflowTestHost.Timeout);
        Assert.Single(host.Robot.Log, m => m.Message.Contains("extension inventory") && m.Message.Contains("AppInsightsActivityExtension"));
        var (events, _) = await host.Events(app.Id, expectDisabledWarning: true);
        Assert.Empty(events);
    }

    private static void Match(string name, string[] events)
    {
        var path = Path.Combine(WorkflowTestHost.Folder, name + ".events.txt");
        File.WriteAllLines(path + ".received", events);
        Assert.Equal(File.ReadAllLines(path), events);
    }
}

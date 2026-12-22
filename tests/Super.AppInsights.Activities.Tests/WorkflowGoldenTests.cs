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
        var root = WorkflowTestHost.Load(name);
        // Model a non-isolated invocation by composing the loaded child into the same definition.
        if (name == "Child")
            root = new Sequence { DisplayName = "Parent", Activities = { new SuperInitialize(), root } };
        await using var host = new WorkflowTestHost();
        var app = host.Create(root, out var completed);
        app.Run(WorkflowTestHost.Timeout);
        await completed.WaitAsync(WorkflowTestHost.Timeout);
        var (events, operations) = await host.Events(app.Id);
        Assert.Single(host.Robot.Log, m => m.Message.Contains("AppInsightsActivityExtension"));
        Assert.Contains("Event | " + expected, events);
        Assert.Single(operations.Distinct());
        Match(name, events);
    }

    [Fact]
    public async Task ReloadKeepsTheInstanceButNeedsFreshInitialization()
    {
        var root = WorkflowTestHost.Load("Resume");
        var store = new MemoryInstanceStore();
        await using var host = new WorkflowTestHost();
        var timeout = WorkflowTestHost.Timeout;
        var first = host.Create(root, out var firstCompleted);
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
        try
        {
            first.Run(timeout);
            var transition = await Task.WhenAny(idle.Task, firstCompleted).WaitAsync(timeout);
            await transition;
            Assert.Same(idle.Task, transition);
            Assert.NotNull(original);
            Assert.NotNull(originalRun);
            first.Persist(timeout);
            first.Unload(timeout);
            await unloaded.WaitAsync(timeout);
        }
        finally
        {
            // Unloading does not close the root. Give the first exporter an explicit final flush.
            original?.Dispose();
        }

        var second = host.Create(root, out var completed);
        second.InstanceStore = store;
        var saved = WatchUnload(second);
        int? extensionsBeforeReinitialization = null;
        second.Extensions.Add(new Action<ActivityContext>(context =>
            extensionsBeforeReinitialization = SuperExtensions.ForRun(context).Count));
        second.Load(id, timeout);
        Assert.Equal(id, second.Id);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, timeout));
        await completed.WaitAsync(timeout);
        await saved.WaitAsync(timeout);
        Assert.Equal(0, extensionsBeforeReinitialization);
        Assert.Equal(2, host.Robot.Log.Count(m => m.Message.Contains("AppInsightsActivityExtension")));
        var (events, operations) = await host.Events(id);
        Assert.Contains("Event | Started", events);
        Assert.Contains("Event | Resumed", events);
        Match("Resume", events);
        Assert.Equal(originalRun.TraceId, operations[0]);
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
        Assert.Single(host.Robot.Log, m => m.Message.Contains("AppInsightsActivityExtension"));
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

using System.Activities;
using System.Activities.Statements;
using Super.Config.Activities;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ConfigurationReloadTests
{
    private const string Setting = "SUPER_EXTENSIONS_AUTOMATIC_ATTACH";
    private const string Parent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

    [Theory]
    [InlineData(true, false, null, false)]
    [InlineData(true, true, null, false)]
    [InlineData(false, false, null, false)]
    [InlineData(false, true, null, true)]
    // Tracking that the caller or an operator asked for changes nothing for the workflow.
    [InlineData(false, false, "Linked", false)]
    [InlineData(false, true, "Linked", true)]
    [InlineData(false, true, "Always", true)]
    public async Task OnlyAWorkflowWithoutSuperInitializeCanLoadANewSnapshot(
        bool monitored, bool rebuild, string? automatic, bool succeeds)
    {
        try
        {
            Environment.SetEnvironmentVariable(Setting, automatic);
            await Reload(monitored, rebuild, automatic, succeeds);
        }
        finally { Environment.SetEnvironmentVariable(Setting, null); }
    }

    private static async Task Reload(bool monitored, bool rebuild, string? automatic, bool succeeds)
    {
        var timeout = TimeSpan.FromSeconds(15);
        var store = new MemoryInstanceStore();
        Sequence Body()
        {
            var handle = new Variable<LoadedConfiguration>("settings");
            var body = new Sequence
            {
                Variables = { handle },
                Activities = { new LoadConfiguration { Configuration = handle } }
            };
            if (monitored) body.Activities.Add(new SuperInitialize());
            body.Activities.Add(new WaitForSignal());
            if (rebuild) body.Activities.Add(new LoadConfiguration { Configuration = handle });
            body.Activities.Add(new ValidateConfiguration { Configuration = handle, ThrowOnInvalid = true });
            return body;
        }
        var root = new DynamicActivity
        {
            Properties = { new() { Name = "in_TraceParent", Type = typeof(InArgument<string>) } },
            Implementation = Body
        };

        // The bookmark reports the segment of each part in which Super is attached.
        var segments = new List<int?>();
        var observer = new Action<ActivityContext>(context => segments.Add(SuperExtensions.ContextForRun(context)?.Segment));
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new WorkflowApplication(root, automatic == "Linked"
            ? new Dictionary<string, object> { ["in_TraceParent"] = Parent } : new Dictionary<string, object>())
        {
            InstanceStore = store,
            Idle = e => { if (e.Bookmarks.Count > 0) idle.TrySetResult(); }
        };
        first.Extensions.Add(observer);
        first.Run(timeout);
        await idle.Task.WaitAsync(timeout);
        first.Unload(timeout);

        var finished = new TaskCompletionSource<WorkflowApplicationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new WorkflowApplication(root)
        {
            InstanceStore = store,
            Completed = result => finished.TrySetResult(result),
            Aborted = result => finished.TrySetException(result.Reason),
            OnUnhandledException = _ => UnhandledExceptionAction.Terminate
        };
        resumed.Extensions.Add(observer);
        resumed.Load(first.Id, timeout);
        Assert.Equal(BookmarkResumptionResult.Success, resumed.ResumeBookmark(WaitForSignal.BookmarkName, null, timeout));
        var end = await finished.Task.WaitAsync(timeout);
        Assert.Equal(monitored || automatic != null ? [1, 2] : [null, null], segments);
        if (succeeds)
        {
            Assert.Null(end.TerminationException);
            Assert.Equal(ActivityInstanceState.Closed, end.CompletionState);
        }
        else
        {
            var failure = Assert.IsAssignableFrom<InvalidOperationException>(end.TerminationException);
            Assert.Contains(rebuild ? "before initializing Super" : "Load Configuration", failure.Message);
        }
    }
}

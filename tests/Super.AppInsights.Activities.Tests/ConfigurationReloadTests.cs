using System.Activities;
using System.Activities.Statements;
using Super.Config.Activities;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ConfigurationReloadTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task OnlyAnUnboundInstanceCanLoadANewSnapshot(bool monitored, bool rebuild, bool succeeds)
    {
        var timeout = TimeSpan.FromSeconds(15);
        var store = new MemoryInstanceStore();
        var handle = new Variable<LoadedConfiguration>("settings");
        var root = new Sequence
        {
            Variables = { handle },
            Activities = { new LoadConfiguration { Configuration = handle } }
        };
        if (monitored) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new WaitForSignal());
        if (rebuild) root.Activities.Add(new LoadConfiguration { Configuration = handle });
        root.Activities.Add(new ValidateConfiguration { Configuration = handle, ThrowOnInvalid = true });

        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new WorkflowApplication(root) { InstanceStore = store, Idle = _ => idle.TrySetResult() };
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
        resumed.Load(first.Id, timeout);
        Assert.Equal(BookmarkResumptionResult.Success, resumed.ResumeBookmark(WaitForSignal.BookmarkName, null, timeout));
        var end = await finished.Task.WaitAsync(timeout);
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

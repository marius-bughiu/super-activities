using System.Activities;
using System.Activities.Statements;
using Super.TestFixtures;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class PersistenceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ResumingInAnotherApplicationPreservesVariablesAndUsesTheNewHost()
    {
        var state = new Variable<string>("State");
        var root = new Sequence
        {
            Variables = { state },
            Activities =
            {
                new Assign<string> { To = state, Value = "before unload" },
                new WaitForSignal(),
                new WriteLine { Text = state },
            }
        };
        var store = new MemoryInstanceStore();
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new WorkflowApplication(root)
        {
            InstanceStore = store,
            Idle = _ => idle.TrySetResult(),
            Unloaded = _ => unloaded.TrySetResult(),
            Aborted = e =>
            {
                idle.TrySetException(e.Reason);
                unloaded.TrySetException(e.Reason);
            },
        };
        var id = first.Id;
        var hosts = new List<string>();
        first.Extensions.Add(new Action<ActivityContext>(_ => hosts.Add("first")));
        first.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        first.Persist(Timeout);
        first.Unload(Timeout);
        await unloaded.Task.WaitAsync(Timeout);
        Assert.Equal(["first"], hosts);

        var completed = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new WorkflowApplication(root)
        {
            InstanceStore = store,
            Completed = e => completed.TrySetResult(e.CompletionState),
            Unloaded = _ => released.TrySetResult(),
            Aborted = e =>
            {
                completed.TrySetException(e.Reason);
                released.TrySetException(e.Reason);
            },
        };
        using var output = new StringWriter();
        second.Extensions.Add(output);
        second.Extensions.Add(new Action<ActivityContext>(_ => hosts.Add("second")));
        second.Load(id, Timeout);
        Assert.Equal(id, second.Id);
        Assert.Equal(WaitForSignal.BookmarkName, Assert.Single(second.GetBookmarks(Timeout)).BookmarkName);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        Assert.Equal(ActivityInstanceState.Closed, await completed.Task.WaitAsync(Timeout));
        // The asynchronous final save runs after Completed. Observe that it removes the snapshot.
        await released.Task.WaitAsync(Timeout);
        Assert.Equal("before unload" + Environment.NewLine, output.ToString());
        Assert.Equal(["first", "second"], hosts);
        var third = new WorkflowApplication(root) { InstanceStore = store };
        var error = Assert.Throws<InvalidOperationException>(() => third.Load(id, Timeout));
        Assert.Contains(id.ToString(), error.Message);
    }
}

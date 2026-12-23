using System.Activities;
using System.Activities.Statements;
using System.Globalization;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class RootFlushTests : IDisposable
{
    private readonly RecordingSink _sink = new();
    private readonly List<int> _flushes = new();
    private readonly AppInsightsActivityExtension _extension;

    public RootFlushTests()
    {
        _sink.OnFlush = () => _flushes.Add(_sink.Sent.Count);
        _extension = AppInsights.Create(new AppInsightsSettings(), _sink);
    }

    [Fact]
    public void FlushesAfterTheTrackedRootClosesEvenWhenItsIdIsNotOne()
    {
        var tracked = new Sequence { Activities = { new WriteMessage { Message = "child" } } };
        var outer = new Sequence { Activities = { tracked } };
        new WorkflowInvoker(outer).UseSuperExtensions(tracked, [_extension]).Invoke();

        Assert.NotEqual("1", tracked.Id);
        Assert.True(_sink.Sent.Count >= 2);
        AssertRootFlush(tracked, "Closed");
    }

    [Fact]
    public void FlushesWhenTheTrackedRootFaults()
    {
        // The enclosing Sequence would be canceled while the Throw itself faults.
        var tracked = new Throw
        {
            Exception = new InArgument<Exception>(_ => new InvalidOperationException())
        };
        // Catch outside the tracked subtree so CoreWF emits the fault records before the host exits.
        var outer = new TryCatch
        {
            Try = tracked,
            Catches = { new Catch<InvalidOperationException>
            {
                Action = new ActivityAction<InvalidOperationException> { Handler = new Sequence() }
            } }
        };
        new WorkflowInvoker(outer).UseSuperExtensions(tracked, [_extension]).Invoke();

        AssertRootFlush(tracked, "Faulted");
    }

    [Fact]
    public async Task FlushesWhenTheRootIsCanceled()
    {
        var root = new Sequence { Activities = { new Delay { Duration = TimeSpan.FromMinutes(1) } } };
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [_extension]);
        app.Idle = _ => idle.TrySetResult();
        app.Completed = e => done.TrySetResult(e.CompletionState);
        app.Aborted = e => done.TrySetException(e.Reason);
        app.Run();
        await idle.Task.WaitAsync(TimeSpan.FromSeconds(10));
        app.Cancel();

        Assert.Equal(ActivityInstanceState.Canceled, await done.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        AssertRootFlush(root, "Canceled");
    }

    [Fact]
    public void ThrowingSinkCannotBreakTheWorkflow()
    {
        _sink.OnFlush = () =>
        {
            _flushes.Add(_sink.Sent.Count);
            throw new InvalidOperationException("Sink unavailable");
        };
        var root = new Sequence { Activities = { new Sequence() } };
        new WorkflowInvoker(root).UseSuperExtensions(root, [_extension]).Invoke();

        AssertRootFlush(root, "Closed");
    }

    private void AssertRootFlush(Activity root, string state)
    {
        // Assert before disposal so a cleanup flush cannot mask a missed workflow completion.
        Assert.NotEmpty(_sink.Sent);
        // A long run can send a partial batch before root completion.
        Assert.NotEmpty(_flushes);
        Assert.Equal(_sink.Sent.Count, _flushes[^1]);
        Assert.All(_flushes.Zip(_flushes.Skip(1)), pair => Assert.True(pair.First < pair.Second));
        var last = _sink.Sent[^1];
        Assert.Equal(root.Id, last.Properties["ActivityId"]);
        Assert.Equal(state, last.Properties["State"]);
        Assert.True(double.Parse(last.Properties["DurationMs"], NumberStyles.Float, CultureInfo.InvariantCulture) >= 0);
    }

    public void Dispose()
    {
        _sink.OnFlush = null;
        _extension.Dispose();
        _sink.Dispose();
    }
}

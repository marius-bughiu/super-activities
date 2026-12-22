using System.Activities;
using System.Activities.Statements;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class RootFlushTests : IDisposable
{
    private readonly StubTelemetryChannel _channel = new();
    private readonly List<int> _flushes = new();
    private readonly TelemetryConfiguration _configuration;
    private readonly AppInsightsActivityExtension _extension;

    public RootFlushTests()
    {
        SuperExtensions.Clear();
        _channel.OnFlush = () => _flushes.Add(_channel.Sent.Count);
        _configuration = new TelemetryConfiguration
        {
            ConnectionString = "InstrumentationKey=00000000-0000-0000-0000-000000000000",
            TelemetryChannel = _channel
        };
        _extension = AppInsights.Register(new AppInsightsSettings(), _configuration);
    }

    [Fact]
    public void FlushesAfterTheTrackedRootClosesEvenWhenItsIdIsNotOne()
    {
        var tracked = new Sequence { Activities = { new Sequence() } };
        var outer = new Sequence { Activities = { tracked } };
        new WorkflowInvoker(outer).UseSuperExtensions(tracked).Invoke();

        Assert.NotEqual("1", tracked.Id);
        Assert.True(_channel.Sent.Count >= 2);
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
        new WorkflowInvoker(outer).UseSuperExtensions(tracked).Invoke();

        AssertRootFlush(tracked, "Faulted");
    }

    [Fact]
    public async Task FlushesWhenTheRootIsCanceled()
    {
        var root = new Sequence { Activities = { new Delay { Duration = TimeSpan.FromMinutes(1) } } };
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root).UseSuperExtensions(root);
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
    public void ThrowingChannelCannotBreakTheWorkflow()
    {
        _channel.OnFlush = () =>
        {
            _flushes.Add(_channel.Sent.Count);
            throw new InvalidOperationException("Channel unavailable");
        };
        var root = new Sequence { Activities = { new Sequence() } };
        new WorkflowInvoker(root).UseSuperExtensions(root).Invoke();

        AssertRootFlush(root, "Closed");
    }

    private void AssertRootFlush(Activity root, string state)
    {
        // Assert before disposal so a cleanup flush cannot mask a missed workflow completion.
        Assert.NotEmpty(_channel.Sent);
        Assert.Equal(_channel.Sent.Count, Assert.Single(_flushes));
        var last = Assert.IsType<EventTelemetry>(_channel.Sent[^1]);
        Assert.Equal(root.Id, last.Properties["ActivityId"]);
        Assert.Equal(state, last.Properties["State"]);
    }

    public void Dispose()
    {
        SuperExtensions.Clear();
        _channel.OnFlush = null;
        _extension.Dispose();
        _configuration.Dispose();
    }
}

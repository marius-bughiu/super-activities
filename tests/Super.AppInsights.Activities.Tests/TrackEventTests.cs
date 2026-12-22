using System.Activities;
using System.Activities.Statements;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities.Tests;

public sealed class TrackEventTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SerializationFailureWarnsOnlyTheExecutingRobot(bool initialize)
    {
        var runtime = TestRobot.Create();
        var other = TestRobot.Create();
        using var outer = new RuntimeScope(other);
        using var host = new TelemetryHost();
        var root = new Sequence();
        if (initialize) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new TrackEvent
        {
            EventName = "OrderPlaced",
            Properties = new InArgument<Dictionary<string, object>>(_ =>
                new Dictionary<string, object> { { "Lines", new BrokenList() } })
        });
        host.Run(root, runtime);
        var sent = Assert.Single(host.Sink.Sent, item => item.Name == "OrderPlaced");
        Assert.Equal("[unformattable:BrokenList]", sent.Properties["Lines"]);
        var warning = Assert.Single(((TestRobot)runtime).Log, line => line.EventType == TraceEventType.Warning);
        Assert.Contains("could not JSON-serialize", warning.Message);
        Assert.DoesNotContain("private details", warning.Message);
        Assert.Empty(((TestRobot)other).Log);
    }

    private sealed class BrokenList : IEnumerable<string>
    {
        public IEnumerator<string> GetEnumerator() => throw new InvalidOperationException("private details");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task MissingExtensionWarnsOnlyTheCurrentJobEvenWithoutSuperInitialize()
    {
        await using var previous = new WorkflowTestHost(enabled: false);
        var app = previous.Create(new Sequence { Activities = { new SuperInitialize() } }, out var completed);
        app.Run(WorkflowTestHost.Timeout);
        await completed.WaitAsync(WorkflowTestHost.Timeout);
        Assert.Contains(previous.Robot.Log, line => line.Message.Contains("extension inventory"));
        var count = previous.Robot.Log.Count;

        var current = TestRobot.Create();
        InvokeEvent(current);
        InvokeEvent(null);

        var warning = Assert.Single(((TestRobot)current).Log);
        Assert.Equal(TraceEventType.Warning, warning.EventType);
        Assert.Contains("Track Event", warning.Message);
        Assert.Contains("Super Initialize", warning.Message);
        Assert.DoesNotContain("OrderPlaced", warning.Message);
        Assert.Equal(count, previous.Robot.Log.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrUnreadableLoggingFeatureSkipsTheRobotCall(bool throws)
    {
        var runtime = TestRobot.Create();
        ((TestRobot)runtime).SupportsLogging = () => throws ? throw new NotSupportedException() : false;
        InvokeEvent(runtime);
        Assert.Empty(((TestRobot)runtime).Log);
    }

    [Fact]
    public void LogFailureDoesNotFaultTheWorkflow()
    {
        var runtime = TestRobot.Create();
        ((TestRobot)runtime).ThrowAfterLogging = true;
        InvokeEvent(runtime);
        Assert.Equal(TraceEventType.Warning, Assert.Single(((TestRobot)runtime).Log).EventType);
    }

    [Fact]
    public void DormantExtensionKeepsOnlyItsOwnConfigurationWarning()
    {
        var runtime = TestRobot.Create();
        using var scope = new RuntimeScope(runtime);
        using var dormant = AppInsights.Create(new AppInsightsSettings());
        var root = new TrackEvent { EventName = "OrderPlaced" };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [dormant]);
        invoker.Extensions.Add(runtime);
        invoker.Invoke();

        var warning = Assert.Single(((TestRobot)runtime).Log);
        Assert.Equal(TraceEventType.Warning, warning.EventType);
        Assert.Contains("dormant", warning.Message);
    }

    [Fact]
    public void DisabledExtensionDoesNotReportMissingInitialization()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { Enabled = false });
        var runtime = TestRobot.Create();
        host.Run(new TrackEvent { EventName = "OrderPlaced" }, runtime);
        Assert.Empty(((TestRobot)runtime).Log);
        Assert.Empty(host.Sink.Sent);
    }

    private static void InvokeEvent(IExecutorRuntime? runtime)
    {
        var invoker = new WorkflowInvoker(new TrackEvent { EventName = "OrderPlaced" });
        if (runtime != null) invoker.Extensions.Add(runtime);
        invoker.Invoke();
    }
}

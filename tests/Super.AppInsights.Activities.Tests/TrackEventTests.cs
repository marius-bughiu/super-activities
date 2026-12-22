using System.Activities;
using System.Activities.Statements;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities.Tests;

public sealed class TrackEventTests
{
    [Fact]
    public void ClearingTheOptionalGridDoesNotPreventDelivery()
    {
        using var host = new TelemetryHost();
        host.Run(new TrackEvent { EventName = "OrderPlaced", EventProperties = null });
        var sent = Assert.Single(host.Sink.Sent, e => e.Name == "OrderPlaced");
        Assert.Equal(2, sent.Properties.Count);
    }

    [Fact]
    public void MissingRowValueFailsValidationWithoutEchoingTheKey()
    {
        var activity = new TrackEvent { EventName = "OrderPlaced", EventProperties = { ["private-key"] = null! } };
        var error = Assert.Throws<InvalidWorkflowException>(() => WorkflowInvoker.Invoke(activity));
        Assert.Contains("value expression", error.Message);
        Assert.DoesNotContain("private-key", error.Message);
    }

    [Fact]
    public void StandaloneSenderReusesMatchingSettingsAndRetiresTheOldClientOnce()
    {
        var pool = new StandaloneSender();
        var warnings = new List<string>();
        var key = Guid.NewGuid().ToString();
        StandaloneSender.Lease Acquire(int timeout) => pool.Acquire(
            new AppInsightsSettings { InstrumentationKey = key, FlushTimeoutSeconds = timeout },
            (line, _) => warnings.Add(line))!;
        using var first = Acquire(2);
        using var same = Acquire(2);
        Assert.Same(first.Delivery, same.Delivery);
        using var changed = Acquire(5);
        using var last = changed.Delivery;
        Assert.NotSame(first.Delivery, last);
        Assert.Equal(3, warnings.Count);
        Assert.All(warnings, line => Assert.Contains("legacy global", line));
        first.Dispose();
        first.Dispose();
        using var again = Acquire(5);
        Assert.Same(last, again.Delivery);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void EmptyNameLogsAnErrorAndSkipsBothStreams(string? name)
    {
        var runtime = TestRobot.Create();
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { EventName = "Step" }, sink);
        var root = new TrackEvent { EventName = new InArgument<string>(_ => name!) };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [client]);
        invoker.Extensions.Add(runtime);
        invoker.Invoke();
        Assert.Empty(sink.Sent);
        var error = Assert.Single(((TestRobot)runtime).Log, line => line.EventType != TraceEventType.Verbose);
        Assert.Equal(TraceEventType.Error, error.EventType);
        Assert.Contains("Event Name", error.Message);

        using var scope = new RuntimeScope(runtime);
        client.TrackCustomEvent(name, null);
        Assert.Empty(sink.Sent);
        Assert.Equal(2, ((TestRobot)runtime).Log.Count(line => line.EventType != TraceEventType.Verbose));
    }

    [Fact]
    public void ExplicitRootRetainsTheDispatchersFlushAndCannotReplaceRunIdentifiers()
    {
        var flushed = 0;
        using var sink = new RecordingSink { OnFlush = () => Interlocked.Increment(ref flushed) };
        using var client = AppInsights.Create(new AppInsightsSettings { CaptureArguments = true }, sink);
        var root = new TrackEvent
        {
            EventName = "OrderPlaced",
            EventProperties =
            {
                ["WorkflowInstanceId"] = new InArgument<string>("fake"),
                ["OperationId"] = new InArgument<string>("fake"),
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [client], captureArguments: true);
        invoker.Invoke();
        Assert.Equal(1, flushed);
        var sent = Assert.Single(sink.Sent);
        Assert.Equal("OrderPlaced", sent.Name);
        Assert.NotEqual(Guid.Empty, Guid.ParseExact(sent.Properties["WorkflowInstanceId"], "D"));
        Assert.NotEqual(Guid.Empty, Guid.ParseExact(sent.Properties["OperationId"], "N"));
        Assert.Equal(2, sent.Properties.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MissingConnectionWarnsOnceWhetherOrNotTrackEventRuns(bool before, bool after)
    {
        var runtime = TestRobot.Create(WorkflowTestHost.Folder);
        var root = new Sequence();
        if (before) root.Activities.Add(new TrackEvent { EventName = "Before" });
        root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new SuperInitialize());
        if (after) root.Activities.Add(new TrackEvent { EventName = "After" });
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(runtime);
        invoker.Invoke();

        var robot = (TestRobot)runtime;
        Assert.Single(robot.Log, m => m.Message.Contains("AppInsightsActivityExtension"));
        var warning = Assert.Single(robot.Log, m => m.EventType == TraceEventType.Warning);
        Assert.Contains("dormant", warning.Message);
        Assert.Contains("Connection string", warning.Message);
        Assert.Null(SuperExtensions.GetActivationExtension<TrackEvent.RunWarnings>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void SkippedEventsWarnOncePerRunEvenWhenReusingTheDefinitionAndRobot(bool enabled, bool initialize)
    {
        var runtime = TestRobot.Create(WorkflowTestHost.Folder,
            new Settings(new Dictionary<string, object> { [AppInsightsSettingKeys.Enabled] = enabled }));
        var root = new Sequence();
        if (initialize) root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new TrackEvent { EventName = "One" });
        root.Activities.Add(new TrackEvent { EventName = "Two" });
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(runtime);
        for (var run = 1; run <= 2; run++)
        {
            invoker.Invoke();
            var warnings = ((TestRobot)runtime).Log.Where(m => m.EventType == TraceEventType.Warning).ToList();
            Assert.Equal(run, warnings.Count);
            Assert.Contains(enabled ? "dormant" : "disabled", warnings.Last().Message);
        }
    }

    [Theory]
    [InlineData("Other.Project.Extension")]
    [InlineData("[\"Other.Project.Extension\"]")]
    [InlineData(" ; ")]
    public void StandaloneDoesNotBypassTheProjectAllowList(string list)
    {
        var runtime = TestRobot.Create(settings: new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = list,
            [AppInsightsSettingKeys.InstrumentationKey] = "invalid",
        }));
        InvokeEvent(runtime);
        var warning = Assert.Single(((TestRobot)runtime).Log, line => line.EventType == TraceEventType.Warning);
        Assert.DoesNotContain(((TestRobot)runtime).Log, line => line.EventType == TraceEventType.Error);
        Assert.Contains("Allowed extension types", warning.Message);
    }

    [Fact]
    public void InvalidStandaloneSettingsGiveASafeErrorAndOneSkipWarning()
    {
        var runtime = TestRobot.Create(settings: new Settings(new Dictionary<string, object>
        {
            [AppInsightsSettingKeys.InstrumentationKey] = "private-input",
        }));
        var invoker = new WorkflowInvoker(new Sequence
        {
            Activities = { new TrackEvent { EventName = "One" }, new TrackEvent { EventName = "Two" } }
        });
        invoker.Extensions.Add(runtime);
        invoker.Invoke();
        var lines = ((TestRobot)runtime).Log;
        Assert.Single(lines, m => m.EventType == TraceEventType.Warning);
        Assert.Contains("connection string", Assert.Single(lines, m => m.EventType == TraceEventType.Error).Message);
        Assert.DoesNotContain(lines, m => m.Message.Contains("private-input"));
    }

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
            EventProperties = { ["Lines"] = new InArgument<object>(_ => new BrokenList()) }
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
        Assert.Contains("Connection string", warning.Message);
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

        var warning = Assert.Single(((TestRobot)runtime).Log, line => line.EventType != TraceEventType.Verbose);
        Assert.Equal(TraceEventType.Warning, warning.EventType);
        Assert.Contains("dormant", warning.Message);
    }

    [Fact]
    public void DisabledExtensionWarnsOnce()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { Enabled = false });
        var runtime = TestRobot.Create();
        host.Run(new TrackEvent { EventName = "OrderPlaced" }, runtime);
        var warning = Assert.Single(((TestRobot)runtime).Log, line => line.EventType != TraceEventType.Verbose);
        Assert.Equal(TraceEventType.Warning, warning.EventType);
        Assert.Contains("disabled", warning.Message);
        Assert.Empty(host.Sink.Sent);
    }

    private static void InvokeEvent(IExecutorRuntime? runtime)
    {
        var invoker = new WorkflowInvoker(new TrackEvent { EventName = "OrderPlaced" });
        if (runtime != null) invoker.Extensions.Add(runtime);
        invoker.Invoke();
    }
}

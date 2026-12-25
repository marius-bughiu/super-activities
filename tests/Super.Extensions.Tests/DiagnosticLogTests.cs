using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class DiagnosticLogTests
{
    private const string Code = "SUPER-D001";
    private const string Private = "private-details-for-this-robot";

    [Theory]
    [InlineData(null, false)]
    [InlineData("0", false)]
    [InlineData("true", false)]
    [InlineData(" 1", false)]
    [InlineData("1", true)]
    public void VerboseDiagnosticsRequireTheExplicitProcessSwitch(string? value, bool expected)
    {
        const string key = "SUPER_DIAGNOSTICS";
        string? previous = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, value);
            Assert.Equal(expected, DiagnosticLog.VerboseEnabled);
        }
        finally { Environment.SetEnvironmentVariable(key, previous); }
    }

    [Fact]
    public void WorkingRobotReceivesOneCodedLineAndUnchangedCallerText()
    {
        using var listener = new Listener();
        var host = JobRuntime.Create(ExecutorFeatureKeys.LogMessage);
        using var scope = new RuntimeScope(host.Executor);
        DiagnosticLog.Write(host.Executor, Code, "Check the settings.", TraceEventType.Warning, "Safe summary");
        RuntimeScope.Log("Existing verbose message", TraceEventType.Verbose);
        RuntimeScope.CaptureLogger()("Worker message", TraceEventType.Error);
        Assert.Equal((TraceEventType.Warning, $"[SuperExtensions] Check the settings. [{Code}]"), host.Entries[0]);
        Assert.Equal((TraceEventType.Verbose, "[SuperExtensions] Existing verbose message"), host.Entries[1]);
        Assert.Equal((TraceEventType.Error, "[SuperExtensions] Worker message"), host.Entries[2]);
        Assert.Equal(3, host.Entries.Count);
        Assert.Empty(listener.Events);
    }

    [Theory]
    [InlineData(TraceEventType.Critical, 1, EventLevel.Critical)]
    [InlineData(TraceEventType.Error, 2, EventLevel.Error)]
    [InlineData(TraceEventType.Warning, 3, EventLevel.Warning)]
    [InlineData(TraceEventType.Information, 4, EventLevel.Informational)]
    [InlineData(TraceEventType.Verbose, 5, EventLevel.Verbose)]
    public void MissingRobotFallsBackToStableCodeAndSeverityOnly(TraceEventType level, int id, EventLevel expected)
    {
        using var listener = new Listener();
        DiagnosticLog.Write(null, Code, Private, level);
        var item = Assert.Single(listener.Events);
        Assert.Equal(id, item.EventId);
        Assert.Equal(expected, item.Level);
        Assert.Equal(new[] { "code", "text", "severity" }, item.PayloadNames);
        Assert.Equal(new object[] { Code, Code, level.ToString() }, item.Payload);
    }

    [Fact]
    public void RobotFreeWorkersShareTheWarningLimitOfTheirOriginalRun()
    {
        const string failure = "SUPER-D009";
        using var listener = new Listener();
        var settings = new RunConfiguration();
        Action<string, TraceEventType> first, second;
        using (new RuntimeScope(null, settings))
        {
            first = RuntimeScope.CaptureLogger(failure);
            second = RuntimeScope.CaptureLogger(failure);
            RunHealth.Warn(failure, Private);
        }

        using var other = new RuntimeScope(null, new RunConfiguration());
        for (int i = 0; i < 100; i++)
            (i % 2 == 0 ? first : second)(Private, TraceEventType.Warning);
        Assert.Equal(3, listener.Events.Count);
        RunHealth.Warn(failure, Private);
        Assert.Equal(4, listener.Events.Count);
        Assert.All(listener.Events, item =>
            Assert.Equal(new object[] { failure, failure, "Warning" }, item.Payload));
        GC.KeepAlive(settings);
    }

    [Fact]
    public void HostSubscriptionsSpendTheirOwnBudgetOutsideTheCallingRobot()
    {
        using var listener = new Listener();
        var host = JobRuntime.Create(ExecutorFeatureKeys.LogMessage);
        using var scope = new RuntimeScope(host.Executor, new RunConfiguration(runtime: host.Executor));
        var registry = ExtensionRegistry.ForHost(Enumerable.Range(1, 6).Select(i =>
            new WorkflowProfileTests.Observer { Name = $"Observer{i}", ThrowOnSubscribe = true }));
        using var dispatcher = ExtensionDispatchTrackingParticipant.ForHost(
            new System.Activities.Statements.Sequence(), false, registry, null);

        Assert.Equal(3, listener.Events.Count(e => Equals(e.Payload?[0], "SUPER-D010")));
        Assert.Empty(host.Messages);
        RunHealth.Warn("SUPER-D010", "Outer run");
        Assert.Contains("Outer run", Assert.Single(host.Messages));
    }

    [Fact]
    public void WarningsOutsideARunAreLimitedPerLogger()
    {
        using var listener = new Listener();
        using var scope = new RuntimeScope(null);
        var first = RuntimeScope.CaptureLogger(Code);
        for (int i = 0; i < 100; i++) first(Private, TraceEventType.Warning);
        Assert.Equal(3, listener.Events.Count);
        RuntimeScope.CaptureLogger(Code)(Private, TraceEventType.Warning);
        Assert.Equal(4, listener.Events.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrThrowingCapabilityDoesNotCallRobotLog(bool throws)
    {
        var host = JobRuntime.Create();
        if (throws) host.ThrowOn = ExecutorFeatureKeys.LogMessage;
        using var listener = new Listener();
        DiagnosticLog.Write(host.Executor, Code, Private, TraceEventType.Information, "Safe summary");
        Assert.Empty(host.Messages);
        Assert.Equal(new object[] { Code, "Safe summary", "Information" }, Assert.Single(listener.Events).Payload);
    }

    [Fact]
    public void ThrowingLoggerCannotExposeInnerMessagesOrCallerTextToTheProcess()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, AttachFailureTests.ThrowingLogger>();
        using var listener = new Listener();
        using var scope = new RuntimeScope(host);
        DiagnosticLog.Write(host, Code, Private, TraceEventType.Error, "Configuration unavailable.");
        RuntimeScope.Log(Private);
        RuntimeScope.CaptureLogger()(Private, TraceEventType.Warning);
        RuntimeScope.LogTo(null, Private);
        DiagnosticLog.Write(null, Private, Private, TraceEventType.Error, Private);
        DiagnosticLog.Write(null, "SUPER-Dabc", Private, TraceEventType.Error, Private);
        Assert.Equal(new object[] { Code, "Configuration unavailable.", "Error" }, Assert.Single(listener.Events).Payload);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BoundCredentialsAreScrubbedBeforeWritingToEitherDestination(bool available)
    {
        var host = available ? JobRuntime.Create(ExecutorFeatureKeys.LogMessage) : JobRuntime.Create();
        var settings = new RunConfiguration(runtime: host.Executor, environment: _ => null,
            inputs: new() { ["Example.Name"] = "asset:Sample", ["Sample"] = Private });
        Assert.True(settings.TryGetValue("Example.Name", out string _));
        host.Messages.Clear();
        using var listener = new Listener();
        using var scope = new RuntimeScope(host.Executor, settings);
        DiagnosticLog.Write(host.Executor, Code, Private, TraceEventType.Warning, Private);
        if (available)
        {
            Assert.Equal($"[SuperExtensions] Configuration details withheld. [{Code}]", Assert.Single(host.Messages));
            Assert.Empty(listener.Events);
        }
        else
        {
            Assert.Empty(host.Messages);
            Assert.Equal(new object[] { Code, "Configuration details withheld.", "Warning" },
                Assert.Single(listener.Events).Payload);
        }
    }

    [Theory]
    [InlineData(true, false, "SUPER-D016", " truncated=7 ")]
    [InlineData(true, true, "SUPER-D016", null)]
    [InlineData(false, false, "SUPER-D031", " truncated=7")]
    [InlineData(false, true, null, null)]
    public void TheEndOfARunWithoutARobotLogCountsShortenedValues(bool initialized, bool nothing, string? code, string? count)
    {
        using var listener = new Listener();
        var health = new RunHealth();
        if (initialized) health.Start(new(SuperAttachState.Attached), null, null);
        listener.Events.Clear();
        foreach (var (sink, fields) in new[] { (Private, 3), ("Other", 4) })
            health.Sinks.Register(sink).Truncate(nothing ? 0 : fields);
        health.Finish(null);
        health.Finish(null);

        var payload = listener.Events.SingleOrDefault()?.Payload;
        Assert.Equal(code, payload?[0]);
        var text = payload?[1] as string ?? "";
        if (count == null) Assert.DoesNotContain("truncated", text);
        else Assert.Contains(count, text);
        Assert.DoesNotContain(Private, text);
    }

    [Fact]
    public void RecursiveRobotAndEventListenerCallsAreContainedAndLaterWritesWork()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, ReentrantRobot>();
        using var listener = new Listener
        {
            OnFirst = () => DiagnosticLog.Write(null, Code, Private, TraceEventType.Error)
        };
        DiagnosticLog.Write(host, Code, "First", TraceEventType.Information);
        Assert.Single(((ReentrantRobot)host).Entries);
        Assert.Empty(listener.Events);
        DiagnosticLog.Write(null, Code, "Second", TraceEventType.Information);
        Assert.Single(listener.Events);
        DiagnosticLog.Write(null, Code, "Third", TraceEventType.Error);
        Assert.Equal(2, listener.Events.Count);
    }

    public class ReentrantRobot : RecordingExecutorRuntime
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = base.Invoke(method, args);
            if (method?.Name == nameof(IExecutorRuntime.LogMessage) && Entries.Count == 1)
            {
                RuntimeScope.LogTo((IExecutorRuntime)(object)this, Private);
                DiagnosticLog.Write(null, Code, Private, TraceEventType.Error);
            }
            return result;
        }
    }

    private sealed class Listener : EventListener
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        internal List<EventWrittenEventArgs> Events { get; } = [];
        internal Action? OnFirst { get; init; }

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "M.Super.Extensions") EnableEvents(source, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs item)
        {
            if (item.EventSource.Name != "M.Super.Extensions" || Environment.CurrentManagedThreadId != _thread) return;
            Events.Add(item);
            if (Events.Count == 1) OnFirst?.Invoke();
        }
    }
}

using System.Activities;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceActivity = System.Diagnostics.Activity;

namespace Super.Activities.Tests;

// ActivityListener and MeterListener subscribe process-wide.
[CollectionDefinition("Wait diagnostics", DisableParallelization = true)]
public sealed class WaitDiagnosticsCollection { }

[Collection("Wait diagnostics")]
public sealed class WaitDiagnosticsTests
{
    [Fact]
    public async Task RecoversAfterFirstPublicationFailsWithoutRegisteringDuplicates()
    {
        const string name = "Super.Activities.Tests.Publication";
        var signals = new WaitDiagnostics(name, "Wait", "wait", "waits", "Waiting after attempt", TraceEventType.Verbose);
        void Retry() => WorkflowInvoker.Invoke(new Probe(BackoffStrategy.Fixed, null, signals));
        using var unrelated = new ActivitySource(name);
        int sourceFailures = 0, metricFailures = 0;
        using (var badTrace = new ActivityListener
        {
            ShouldListenTo = source =>
            {
                if (source.Name != name || source == unrelated) return false;
                sourceFailures++;
                throw new InvalidOperationException("Trace unavailable");
            }
        })
        using (var badMeter = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter.Name != name) return;
                metricFailures++;
                throw new InvalidOperationException("Metric unavailable");
            }
        })
        {
            ActivitySource.AddActivityListener(badTrace);
            badMeter.Start();
            Retry();
        }
        Assert.Equal(1, sourceFailures);
        Assert.Equal(1, metricFailures);

        var sources = new List<ActivitySource>();
        var counters = new List<Instrument>();
        int events = 0, increments = 0;
        using var trace = new ActivityListener
        {
            ShouldListenTo = source =>
            {
                if (source.Name != name) return false;
                sources.Add(source);
                return true;
            },
            Sample = (ref ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = _ => Interlocked.Increment(ref events)
        };
        ActivitySource.AddActivityListener(trace);
        using var meter = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name != name) return;
                counters.Add(instrument);
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meter.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref increments));
        meter.Start();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(Retry)));
        Assert.Equal(8, events);
        Assert.Equal(8, increments);
        Assert.Equal(2, sources.Count);
        Assert.Contains(unrelated, sources);
        Assert.Single(counters);
    }

    [Theory]
    [InlineData(BackoffStrategy.Fixed, "fixed", "exception")]
    [InlineData(BackoffStrategy.Exponential, "exponential", "condition")]
    [InlineData(BackoffStrategy.DecorrelatedJitter, "decorrelated_jitter", "exception")]
    public void OneRetryReportsOnlyOperationalData(BackoffStrategy strategy, string policy, string reason) =>
        AssertSignals(WaitDiagnostics.Retry, strategy, policy, reason, TraceEventType.Warning,
            "Retry With Backoff will retry after attempt 2", "RetryWithBackoff", "retry", "super.activities.retries");

    [Theory]
    [InlineData(BackoffStrategy.Fixed, "fixed", "condition")]
    [InlineData(BackoffStrategy.Exponential, "exponential", "exception")]
    [InlineData(BackoffStrategy.DecorrelatedJitter, "decorrelated_jitter", "condition")]
    public void OnePollReportsOnlyOperationalData(BackoffStrategy strategy, string policy, string reason) =>
        AssertSignals(WaitDiagnostics.Poll, strategy, policy, reason, TraceEventType.Verbose,
            "Poll Until is not ready after attempt 2", "PollUntil", "poll", "super.activities.polls");

    private static void AssertSignals(WaitDiagnostics signals, BackoffStrategy strategy, string policy, string reason,
        TraceEventType level, string text, string operation, string item, string counter)
    {
        var host = DispatchProxy.Create<IExecutorRuntime, Robot>();
        var spans = new List<TraceActivity>();
        using var trace = Listen(spans.Add);
        var counts = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
        using var meter = Measure((instrument, value, tags, _) =>
            counts.Add((instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value))));

        Run(host, strategy, reason == "exception" ? new IOException("private input") : null, signals);

        var message = Assert.Single(((Robot)host).Messages);
        Assert.Equal(level, message.EventType);
        Assert.Equal($"[Super.Activities] {text} ({reason}, {policy}, delay 125.5 ms).", message.Message);
        var span = Assert.Single(spans);
        Assert.Equal(operation, span.OperationName);
        Assert.Empty(span.TagObjects);
        var wait = Assert.Single(span.Events);
        Assert.Equal(item, wait.Name);
        var fields = wait.Tags.ToDictionary(tag => tag.Key, tag => tag.Value);
        Assert.Equal(4, fields.Count);
        Assert.Equal(2, fields[item + ".attempt"]);
        Assert.Equal(125.5, fields[item + ".delay_ms"]);
        Assert.Equal(policy, fields[item + ".strategy"]);
        Assert.Equal(reason, fields[item + ".reason"]);

        var count = Assert.Single(counts);
        Assert.Equal(counter, count.Name);
        Assert.Equal(1, count.Value);
        Assert.Equal(2, count.Tags.Count);
        Assert.Equal(policy, count.Tags[item + ".strategy"]);
        Assert.Equal(reason, count.Tags[item + ".reason"]);
    }

    [Fact]
    public async Task PollUntilReportsEachActualWaitWithoutTheValue()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, Robot>();
        var checks = 0;
        var timers = new ManualTimers();
        await new Job(new PollUntil<string>
        {
            Body = new ActivityAction { Handler = new Step(() => { if (++checks == 2) throw new IOException("private error"); }) },
            Value = new Read<string>(() => "private value"),
            Condition = new Read<bool>(() => false),
            NotReadyOn = "System.IO.IOException",
            Timeout = TimeSpan.FromSeconds(4)
        }, timers, extensions: [host]).RunToEnd(timers);

        Assert.Equal(
        [
            "[Super.Activities] Poll Until is not ready after attempt 1 (condition, exponential, delay 1000 ms).",
            "[Super.Activities] Poll Until is not ready after attempt 2 (exception, exponential, delay 2000 ms).",
            "[Super.Activities] Poll Until is not ready after attempt 3 (condition, exponential, delay 1000 ms)."
        ], ((Robot)host).Messages.Select(line => line.Message));
    }

    [Fact]
    public void WorksWithoutSubscribersOrRobotLogging()
    {
        Run(null);
        var host = DispatchProxy.Create<IExecutorRuntime, Robot>();
        var robot = (Robot)host;
        robot.Supported = false;
        Run(host);
        Assert.Empty(robot.Messages);
        robot.Supported = true;
        Run(host);
        Assert.Single(robot.Messages);
    }

    [Fact]
    public void BrokenLoggerAndMetricListenerDoNotPreventTracing()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, Robot>();
        ((Robot)host).ThrowOnLog = true;
        var calls = 0;
        using var meter = Measure((_, _, _, _) =>
        {
            // .NET 8 keeps calling a disposed listener. Leave the waits of other tests alone.
            if (++calls == 1) throw new InvalidOperationException("Metric listener unavailable");
        });
        var spans = new List<TraceActivity>();
        using var trace = Listen(spans.Add);

        Run(host);

        Assert.Single(((Robot)host).Messages);
        Assert.Equal(1, calls);
        Assert.Single(spans);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrokenTraceListenerLeavesTheAmbientSpanIntact(bool failOnStart)
    {
        var calls = 0;
        void Fail(TraceActivity _)
        {
            calls++;
            throw new InvalidOperationException("Trace listener unavailable");
        }

        using var trace = Listen(failOnStart ? null : Fail, failOnStart ? Fail : null);
        Run(null);
        Assert.Equal(1, calls);
    }

    private static ActivityListener Listen(Action<TraceActivity>? stop, Action<TraceActivity>? start = null)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Super.Activities",
            Sample = (ref ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = start,
            ActivityStopped = stop
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static MeterListener Measure(MeasurementCallback<long> callback)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, subscriber) =>
            {
                if (instrument.Meter.Name == "Super.Activities") subscriber.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback(callback);
        listener.Start();
        return listener;
    }

    private static void Run(IExecutorRuntime? host, BackoffStrategy strategy = BackoffStrategy.Fixed,
        Exception? failure = null, WaitDiagnostics? signals = null)
    {
        var invoker = new WorkflowInvoker(new Probe(strategy, failure, signals));
        if (host is not null) invoker.Extensions.Add(host);
        invoker.Invoke();
    }

    private sealed class Probe(BackoffStrategy strategy, Exception? failure, WaitDiagnostics? signals = null) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
            using var parent = new TraceActivity("parent").Start();
            (signals ?? WaitDiagnostics.Retry).Record(context, 2, TimeSpan.FromMilliseconds(125.5), strategy, failure);
            Assert.Same(parent, TraceActivity.Current);
        }
    }

    public class Robot : DispatchProxy
    {
        public List<LogMessage> Messages { get; } = [];
        public bool Supported { get; set; } = true;
        public bool ThrowOnLog { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IExecutorRuntime.HasFeature))
                return Supported && args is [string key] && key == ExecutorFeatureKeys.LogMessage;
            if (method?.Name == nameof(IExecutorRuntime.LogMessage) && args is [LogMessage line])
            {
                Messages.Add(line);
                if (ThrowOnLog) throw new InvalidOperationException("Robot logger unavailable");
            }
            return null;
        }
    }
}

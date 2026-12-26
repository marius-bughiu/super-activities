using System.Activities;
using System.Activities.Statements;
using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Security;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class DeliveryTests
{
    [Theory]
    [InlineData("refused")]
    [InlineData("silent")]
    [InlineData("busy")]
    [InlineData("endless")]
    public void ADeadCollectorCostsAtMostTheFlushBudget(string how)
    {
        using var receiver = new Receiver
        {
            Answer = _ => how switch
            {
                "busy" => Receiver.Reply(503),
                // A body that never ends must not hold the job either.
                "endless" => new("HTTP/1.1 200 OK\r\nContent-Length: 9\r\n\r\n"u8.ToArray(), Hold: true),
                _ => Receiver.Silence,
            }
        };
        using var job = new TestJob(how == "refused" ? Receiver.Closed() : receiver.Address);
        job.Settings[Keys.FlushTimeoutSeconds] = 2;
        // Measure from the last activity to the end of the job.
        var time = new Stopwatch();
        job.Run(Workflow(Work("First"), new InvokeAction { Action = new ActivityAction { Handler = new Start(time) } }));

        // Disposal shares the deadline of the flush before it.
        Assert.InRange(time.Elapsed.TotalSeconds, 1.9, 3.9);
        // The run summary is a second warning if the worker has already counted the canceled batch.
        var warning = Assert.Single(job.Warnings, message => !message.Contains("run summary"));
        Assert.Contains("OpenTelemetry flush timed out after 2 s. Unsent spans may be lost.", warning);
    }

    private sealed class Start(Stopwatch time) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => time.Start();
    }

    [Fact]
    public void AShortOutageLosesNothing()
    {
        using var receiver = new Receiver { Answer = i => Receiver.Reply(i == 0 ? 503 : 200, headers: "Retry-After: 0\r\n") };
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(Work("Step")));
        Assert.Equal(receiver.Requests[0].Body, receiver.Requests[1].Body);
        Assert.Contains(ReceivedSpan.Read(receiver.Requests[1].Body), span => span.Name == "Step");
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData(401, "returned HTTP 401")]
    [InlineData(200, "rejected some of its spans")]
    public void ARefusalIsReportedOnceWithoutHeadersOrServerText(int status, string expected)
    {
        var partial = EncoderTests.Response(output =>
        {
            output.WriteTag(1, Google.Protobuf.WireFormat.WireType.Varint);
            output.WriteInt64(1);
            output.WriteTag(2, Google.Protobuf.WireFormat.WireType.LengthDelimited);
            output.WriteString("private detail synthetic-header");
        });
        using var receiver = new Receiver { Answer = _ => Receiver.Reply(status, partial) };
        using var job = new TestJob(receiver.Address);
        using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", "x-key=synthetic-header"), ("SUPER_DIAGNOSTICS", "Verbose")))
            // Two batches fail in the same way.
            job.Run(Workflow(Work("First"), Until(() => receiver.Requests.Length > 0), Work("Last")));

        Assert.True(receiver.Requests.Length >= 2);
        Assert.All(receiver.Requests, request => Assert.Equal("synthetic-header", request.Headers["x-key"]));
        Assert.Contains(expected, Assert.Single(job.Warnings, message => message.Contains("The OpenTelemetry collector")));
        Assert.Matches(@"OpenTelemetry\(accepted=(\d+) exported=0 dropped=0 failed=\1 pending=0\)",
            Assert.Single(job.Warnings, message => message.Contains("run summary")));
        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains("private") || message.Contains("synthetic") ||
            message.Contains("x-key") || message.Contains(receiver.Address));
    }

    [Fact]
    public void SpansLeaveDuringALongJob()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(Work("First"), Until(() => receiver.Spans.Any(span => span.Name == "First"))));
        Assert.Single(receiver.Spans, span => span.Name == "First");
    }

    // The job fails here if the worker does not deliver while it runs.
    private static Probe Until(Func<bool> delivered) => new Probe(() => Assert.True(SpinWait.SpinUntil(delivered, Limit / 2)));

    private sealed class Probe(Action act) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => act();
    }

    [Fact]
    public void AStuckCollectorCannotFillMemory()
    {
        using var receiver = new Receiver { Answer = _ => Receiver.Silence };
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.FlushTimeoutSeconds] = 1;
        // On a slow machine the first request would otherwise expire and make room for the next batch.
        job.Settings[Keys.TimeoutMs] = 0;
        job.Settings[SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[],"perJob":100000,"perMinute":100000}""";
        var seen = new List<SuperStatus>();
        job.Run(Workflow(new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, 15_000)),
            Body = new ActivityAction<int> { Handler = new Sequence() }
        }, ReadStatus(seen, status => new GetSuperStatus { Status = status })));

        var sink = Assert.Single(Assert.Single(seen).Sinks);
        Assert.Equal(("OpenTelemetry", 0), (sink.Name, sink.Exported));
        // The queue holds 12,288 spans. The worker has taken at most one batch from it.
        Assert.InRange(sink.Accepted, 12_288, 12_288 + 512);
        Assert.True(sink.Dropped > 2_000);
        Assert.Contains(job.Warnings, message => message.Contains("SUPER-D008"));
    }

    [Fact]
    public void AFullQueueStillTakesTheJobSpan()
    {
        using var resume = new ManualResetEventSlim();
        using var receiver = new Receiver
        {
            Answer = request =>
            {
                if (request == 0) resume.Wait(Limit);
                return Receiver.Reply(200);
            }
        };
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.FlushTimeoutSeconds] = 30;
        job.Settings[Keys.TimeoutMs] = 0;
        job.Settings[SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[],"perJob":100000,"perMinute":100000}""";
        job.Run(Workflow(new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, 15_000)),
            Body = new ActivityAction<int> { Handler = new Sequence() }
        }, new Probe(() => _ = Task.Delay(1000).ContinueWith(_ => resume.Set()))));

        var spans = receiver.Spans;
        Assert.InRange(spans.Length, 12_288, 12_288 + 512 + 1);
        Assert.Equal("Order entry", Assert.Single(spans, span => span.ParentId == null).Name);
    }

    [Fact]
    public async Task ConcurrentJobsKeepTheirOwnCollectorHeadersAndResource()
    {
        var jobs = Enumerable.Range(0, 6).Select(i => (Receiver: new Receiver(), Name: $"Service {i}", Key: $"collector-key-{i}")).ToArray();
        await Task.WhenAll(jobs.Select(item => Task.Run(() =>
        {
            using var job = new TestJob(item.Receiver.Address);
            job.Settings[Keys.ServiceName] = item.Name;
            job.Settings[Keys.Headers] = "asset:Collector";
            var root = Workflow(Work(item.Name), new Delay { Duration = TimeSpan.FromMilliseconds(20) });
            var secret = new Dictionary<string, SecureString> { ["Collector"] = new NetworkCredential("", "x-key=" + item.Key).SecurePassword };
            ((SuperInitialize)root.Activities[0]).Credentials = new InArgument<Dictionary<string, SecureString>>(_ => secret);
            job.Run(root);

            Assert.All(item.Receiver.Requests, request => Assert.Equal(item.Key, request.Headers["x-key"]));
            Assert.Equal([job.Id.ToString("N")], item.Receiver.Spans.Select(span => span.TraceId).Distinct());
            Assert.All(item.Receiver.Spans, span => Assert.Equal(item.Name, span.Resource["service.name"]));
            Assert.Single(item.Receiver.Spans, span => span.Name == item.Name);
            Assert.Empty(job.Warnings);
            Assert.DoesNotContain(job.Robot.Messages, message => message.Contains(item.Key));
        })));
        foreach (var (receiver, _, _) in jobs) receiver.Dispose();
    }

    [Fact]
    public void AHostThatReportsActivitiesBeforeTheJobIsKnownGetsOneTrace()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var root = new Sequence { DisplayName = "Main", Activities = { Work("Early"), Initialize(), Work("Late") } };
        using (var supplied = new OpenTelemetryExtension(new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address })))
        {
            var settings = new ProjectSettings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = Everything });
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [supplied], projectSettings: settings);
            invoker.Extensions.Add(job.Executor);
            invoker.Invoke(Limit);
        }

        var spans = receiver.Spans;
        // The first span has left before Super Initialize reads the job. A backend joins spans by the trace ID
        // and would show a second service for another name or instance.
        Assert.Single(spans.Select(span => span.TraceId).Distinct());
        Assert.StartsWith("unknown_service:", (string)Assert.Single(spans.Select(span => span.Resource["service.name"]).Distinct()));
        Assert.Single(spans.Select(span => span.Resource["service.instance.id"]).Distinct());
        // The job is still added as soon as it is known.
        Assert.DoesNotContain(TelemetryConventions.JobKey, Assert.Single(spans, span => span.Name == "Early").Resource.Keys);
        Assert.Contains(TelemetryConventions.JobKey, Assert.Single(spans, span => span.Name == "Late").Resource.Keys);
        var main = Assert.Single(spans, span => span.Name == "Main");
        Assert.All(["Early", "Late"], name => Assert.Equal(main.Id, Assert.Single(spans, span => span.Name == name).ParentId));
        Assert.Equal(main.ParentId, Assert.Single(spans, span => span.ParentId == null).Id);
    }

    [Fact]
    public async Task OneSuppliedInstanceSeparatesItsRuns()
    {
        using var receiver = new Receiver();
        var root = new Sequence { DisplayName = "Main", Activities = { Work("Step"), new Delay { Duration = TimeSpan.FromMilliseconds(20) } } };
        using (var supplied = new OpenTelemetryExtension(new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address })))
        {
            var settings = new ProjectSettings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = Everything });
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
                new WorkflowInvoker(root).UseSuperExtensions(root, [supplied], projectSettings: settings).Invoke(Limit))));
            // The host still owns the instance. Each run has already sent its spans.
            var traces = receiver.Spans.GroupBy(span => span.TraceId).ToArray();
            Assert.Equal(4, traces.Length);
            Assert.All(traces, trace =>
            {
                var job = Assert.Single(trace, span => span.ParentId == null);
                Assert.Equal("Main", job.Name);
                Assert.Single(trace, span => span.Name == "Step");
                Assert.Single(trace.Select(span => span.Resource["service.instance.id"]).Distinct());
            });
            Assert.Equal(4, receiver.Spans.Select(span => span.Resource["service.instance.id"]).Distinct().Count());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMissingAssetFollowsTheAttachPolicy(bool failJob)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.Headers] = "asset:private-missing";
        job.Settings[SuperExtensionsSettingKeys.FailJobOnAttachFailure] = failJob;
        bool ran = false;
        var root = Workflow(new Probe(() => ran = true));
        if (failJob) Assert.DoesNotContain("private", Assert.Throws<SuperAttachException>(() => job.Run(root)).ToString());
        else job.Run(root);

        Assert.Equal(!failJob, ran);
        Assert.Empty(receiver.Requests);
        Assert.Contains(job.Robot.Messages, message => message.Contains("could not attach", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains("private"));
    }

    [Fact]
    public void AnUnsupportedProtocolNeedsNoAddress()
    {
        using var job = new TestJob("asset:private-missing");
        job.Settings[SuperExtensionsSettingKeys.FailJobOnAttachFailure] = true;
        bool ran = false;
        using (new Variables(("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc"))) job.Run(Workflow(new Probe(() => ran = true)));
        Assert.True(ran);
        Assert.Contains("gRPC is not supported", Assert.Single(job.Warnings));
    }

    [Fact]
    public async Task AStoppedExporterEncodesNothing()
    {
        var settings = SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", Receiver.Closed())])!;
        using var client = new OtlpClient(new HttpClient(), settings);
        var sink = new RecordSink<SpanRecord>("spans", static span => (span.Run, span.Origin), new SpanEncoder(settings).Write,
            settings, client, (message, _) => Assert.Fail(message));
        var run = new RunContext(Guid.NewGuid(), new(), ValueRedaction.Default);
        var span = new SpanRecord(run, "b7ad6b7169203331", null, "Step", DateTime.UtcNow, DateTime.UtcNow) { Attributes = new Unread() };
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sink.ExportAsync([sink.Wrap(span)], new CancellationToken(canceled: true)).AsTask());
    }

    private sealed class Unread : IReadOnlyList<KeyValuePair<string, object>>
    {
        public int Count => throw new NotSupportedException();
        public KeyValuePair<string, object> this[int index] => throw new NotSupportedException();
        public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void AnInvalidOutboundProfileLeavesTheSinkDormant()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[SuperExtensionsSettingKeys.OutboundHttp] = """{"caBundle":"/private/missing.pem"}""";
        job.Run(Workflow(Work("Step")));
        Assert.Empty(receiver.Requests);
        var error = Assert.Single(job.Warnings, message => message.Contains("SUPER-D021"));
        Assert.Contains("outbound HTTP settings", error);
        Assert.DoesNotContain("private", error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StatusAndConnectivityNameTheSinkAndItsRealAddress(bool automatic)
    {
        using var receiver = new Receiver { Answer = _ => Receiver.Reply(405) };
        using var job = new TestJob(receiver.Address + "/otlp");
        var seen = new List<SuperStatus>();
        var workflow = Workflow(ReadStatus(seen, status => new CheckSuperConnections { Status = status }));
        if (automatic)
        {
            Assert.IsType<SuperInitialize>(workflow.Activities[0]);
            workflow.Activities.RemoveAt(0);
            job.Settings[SuperExtensionsSettingKeys.AutomaticAttach] = "Always";
        }
        job.Run(workflow);

        var status = Assert.Single(seen);
        Assert.Contains("Super.OpenTelemetry.Activities.OpenTelemetryExtension", status.Extensions);
        var sink = Assert.Single(status.Sinks);
        Assert.Equal("OpenTelemetry", sink.Name);
        Assert.Equal((true, 405), (sink.Connectivity!.Reachable, sink.Connectivity.StatusCode));
        Assert.Contains(receiver.Requests, request => request is { Method: "HEAD", Path: "/otlp/v1/traces" });
    }

    [Theory]
    [InlineData("explicit")]
    [InlineData("system")]
    public void ALoopbackCollectorNeverSharesItsHeadersWithAProxy(string mode)
    {
        using var collector = new Receiver();
        using var proxy = new Receiver();
        using var job = new TestJob(collector.Address);
        job.Settings[SuperExtensionsSettingKeys.OutboundHttp] = mode == "explicit"
            ? $$"""{"proxyMode":"explicit","proxyUrl":"{{proxy.Address}}"}"""
            // A timeout of its own gives this test a new connection pool, which reads the proxy set below.
            : """{"connectTimeoutMs":9876}""";
        var seen = new List<SuperStatus>();
        var previous = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new EveryHost(proxy.Address);
        try
        {
            using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", "x-key=synthetic-header")))
                job.Run(Workflow(Work("Step"), ReadStatus(seen, status => new CheckSuperConnections { Status = status })));
        }
        finally { HttpClient.DefaultProxy = previous; }

        Assert.Empty(proxy.Requests);
        Assert.Contains(collector.Spans, span => span.Name == "Step");
        Assert.All(collector.Requests.Where(request => request.Method == "POST"),
            request => Assert.Equal("synthetic-header", request.Headers["x-key"]));
        // The connection check takes the same route as the spans.
        Assert.Single(collector.Requests, request => request.Method == "HEAD");
        Assert.True(Assert.Single(Assert.Single(seen).Sinks).Connectivity!.Reachable);
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void AnotherHostIsReachedThroughTheProxy()
    {
        using var proxy = new Receiver();
        using var job = new TestJob("http://collector.example.org:4318");
        job.Settings[SuperExtensionsSettingKeys.OutboundHttp] = $$"""{"proxyMode":"explicit","proxyUrl":"{{proxy.Address}}"}""";
        using (new Variables(("SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP", "true"))) job.Run(Workflow(Work("Step")));

        Assert.Contains(proxy.Spans, span => span.Name == "Step");
        Assert.All(proxy.Requests, request => Assert.Equal("http://collector.example.org:4318/v1/traces", request.Path));
        Assert.Empty(job.Warnings);
    }

    /// <summary>Like HTTP_PROXY without NO_PROXY, this proxy has no exception for loopback addresses.</summary>
    private sealed class EveryHost(string address) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri GetProxy(Uri destination) => new(address);
        public bool IsBypassed(Uri host) => false;
    }

    [Theory]
    [InlineData("unload")]
    [InlineData("abort")]
    public async Task AnInterruptedJobSendsItsOpenActivities(string how)
    {
        using var receiver = new Receiver();
        using var supplied = new OpenTelemetryExtension(new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address }));
        var root = new Sequence
        {
            DisplayName = "Main",
            Activities = { Work("Before"), new Sequence { DisplayName = "Inner", Activities = { new WaitForSignal { DisplayName = "Wait" } } } }
        };
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root) { InstanceStore = new MemoryInstanceStore() }.UseSuperExtensions(root, [supplied],
            projectSettings: new ProjectSettings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = Everything }));
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => ended.TrySetResult();
        app.Aborted = _ => ended.TrySetResult();
        app.Run(Limit);
        await idle.Task.WaitAsync(Limit);
        if (how == "unload") app.Unload(Limit);
        else app.Abort("Stop");
        await ended.Task.WaitAsync(Limit);
        // Waits for the end of the run's own flush.
        supplied.Dispose();

        var spans = receiver.Spans.ToDictionary(span => span.Name == "Main" && span.ParentId == null ? "Job" : span.Name);
        Assert.Equal(["Before", "Inner", "Job", "Main", "Wait"], spans.Keys.Order());
        Assert.Equal(["Closed", "Executing", "Executing", "Executing"],
            new[] { "Before", "Inner", "Main", "Wait" }.Select(name => spans[name].Attributes[Names.ActivityState]));
        // Only an abort is known to be a failure. Nothing claims how an open activity ended.
        Assert.Equal(["Before", "Inner", "Main", "Wait"], spans.Where(pair => pair.Value.Status == 0).Select(pair => pair.Key).Except(["Job"]).Order());
        Assert.Equal(how == "abort" ? 2 : 0, spans["Job"].Status);
        Assert.Equal(how == "abort" ? "Aborted" : null, spans["Job"].Attributes.GetValueOrDefault(Names.RunOutcome));
        Assert.Equal(spans["Inner"].Id, spans["Wait"].ParentId);
    }
}

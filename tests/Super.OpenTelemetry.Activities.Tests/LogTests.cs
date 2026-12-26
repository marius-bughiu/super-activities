using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Diagnostics;
using System.Text;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.TestFixtures;
using UiPath.Core.Activities;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Activity = System.Activities.Activity;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;
using Names = Super.Extensions.TelemetryConventions;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Messages of Log Message activities as a collector receives them.</summary>
public sealed class LogTests
{
    private const string Sampled = """{"successPercent":0,"slowest":0}""",
        Permission = """[{"type":"UiPath.Core.Activities.LogMessage","arguments":["Message"]}]""";

    private static TestJob Job(Receiver receiver, string? policy = null)
    {
        var job = new TestJob(receiver.Address);
        job.Settings[Keys.Logs] = true;
        if (policy != null) job.Settings[SuperExtensionsSettingKeys.VolumePolicy] = policy;
        return job;
    }

    private static LogMessage Log(object text, LogLevel level = LogLevel.Info, string name = "Log Message") =>
        new() { DisplayName = name, Level = level, Message = new InArgument<object>(_ => text) };

    private static ReceivedLog One(Receiver receiver) => Assert.Single(receiver.Logs);

    private static string JobSpan(Receiver receiver) => Assert.Single(receiver.Spans, static span => span.Kind == 2).Id;

    [Fact]
    public void AMessageNamesTheSpanOfItsActivity()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        var raw = new RawRecords();
        job.Run(Workflow(new Sequence { DisplayName = "Invoice", Activities = { Log("Read 3 rows", LogLevel.Warn, "Count") } }), raw);

        var log = One(receiver);
        var span = Assert.Single(receiver.Spans, static span => span.Name == "Count");
        Assert.Equal((job.Id.ToString("N"), span.Id), (log.TraceId, log.SpanId));
        Assert.Equal(("Read 3 rows", 13, "Warn"), (log.Text, log.Severity, log.Level));
        // The job key is the trace ID, so only the sampled flag is set.
        Assert.Equal(1u, log.Flags);
        var record = Assert.Single(raw.Ended.Values, static record => record.Activity.Name == "Count");
        ulong time = (ulong)(record.EventTime - DateTime.UnixEpoch).Ticks * 100;
        Assert.Equal((time, time), (log.Time, log.Observed));
        Assert.Equal(new Dictionary<string, object>
        {
            [Names.ActivityId] = record.Activity.Id,
            [Names.ActivityInstanceId] = record.Activity.InstanceId,
            [Names.ActivityDisplayName] = "Count",
            [Names.WorkflowFile] = "Main.xaml",
        }, log.Attributes);
        Assert.Equal(span.Resource, log.Resource);
        Assert.Equal((span.Scope.Get<string>("name"), span.SchemaUrls), (log.ScopeName, log.SchemaUrls));
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void NothingIsSentWithoutTheSetting()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // The standard variable names an exporter. It says nothing about personal data.
        using (new Variables(("OTEL_LOGS_EXPORTER", "otlp"))) job.Run(Workflow(Log("private")));
        Assert.DoesNotContain(receiver.Requests, Receiver.IsLogs);
        Assert.DoesNotContain(receiver.Requests, static request => Encoding.UTF8.GetString(request.Body).Contains("private"));
        Assert.NotEmpty(receiver.Spans);
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true", false)]
    [InlineData("SUPER_DISABLED_EXTENSIONS", "Super.OpenTelemetry.Activities.OpenTelemetryExtension", false)]
    [InlineData("OTEL_SDK_DISABLED", "true", false)]
    [InlineData("SUPER_OPENTELEMETRY_ENABLED", "false", false)]
    [InlineData("SUPER_OPENTELEMETRY_LOGS", "false", true)]
    [InlineData("OTEL_LOGS_EXPORTER", "none", true)]
    public void EachSwitchTurnsLogsOff(string variable, string value, bool traces)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        using (new Variables((variable, value))) job.Run(Workflow(Log("Hello")));
        Assert.DoesNotContain(receiver.Requests, Receiver.IsLogs);
        Assert.Equal(traces, receiver.Spans.Length > 0);
        Assert.Empty(job.Warnings);
    }

    // The numbers come from the log data model: the first one of each range.
    [Theory]
    [InlineData(LogLevel.Trace, 1, "Trace")]
    [InlineData(LogLevel.Info, 9, "Info")]
    [InlineData(LogLevel.Warn, 13, "Warn")]
    [InlineData(LogLevel.Error, 17, "Error")]
    [InlineData(LogLevel.Fatal, 21, "Fatal")]
    [InlineData((LogLevel)0, 0, null)]
    [InlineData((LogLevel)32, 0, null)]
    public void EachLevelHasItsSeverity(LogLevel level, int severity, string? text)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.MinimumLogLevel] = "trace";
        job.Run(Workflow(Log("Hello", level)));
        Assert.Equal((severity, text), (One(receiver).Severity, One(receiver).Level));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData(null, "Info,None,Warn,Error,Fatal")]
    [InlineData("", "Info,None,Warn,Error,Fatal")]
    [InlineData("Trace", "Trace,Info,None,Warn,Error,Fatal")]
    [InlineData(" warn ", "Warn,Error,Fatal")]
    [InlineData("Fatal", "Fatal")]
    [InlineData("Eror", "")]
    [InlineData("Unspecified", "")]
    [InlineData("9", "")]
    public void MessagesBelowTheMinimumLevelStayOut(string? minimum, string expected)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        if (minimum != null) job.Settings[Keys.MinimumLogLevel] = minimum;
        job.Run(Workflow(Log("Trace", LogLevel.Trace), Log("Info"), new LogMessage { Message = new InArgument<object>(_ => "None") },
            Log("Warn", LogLevel.Warn), Log("Error", LogLevel.Error), Log("Fatal", LogLevel.Fatal)));
        Assert.Equal(expected, string.Join(",", receiver.Logs.Select(static log => log.Text)));
        // A typing error must not send more than intended.
        if (expected.Length > 0) Assert.Empty(job.Warnings);
        else Assert.Contains("must be Trace, Info, Warn, Error, Fatal. OpenTelemetry sends no log messages.",
            Assert.Single(job.Warnings, static text => text.Contains("SUPER-D021")));
    }

    [Fact]
    public void AMessageNamesOnlySpansThatTheTraceHas()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver, Sampled);
        var span = new StartSpan { Name = "Invoice", Activities = { Log("Inside") } };
        job.Run(Workflow(Log("Outside"), span));

        // The successful run sends neither of the two activities. The messages arrive nevertheless.
        Assert.DoesNotContain(receiver.Spans, static span => span.Name == "Log Message");
        var logs = receiver.Logs.ToDictionary(static log => log.Text);
        Assert.Equal(JobSpan(receiver), logs["Outside"].SpanId);
        Assert.Equal(Assert.Single(receiver.Spans, static span => span.Name == "Invoice").Id, logs["Inside"].SpanId);
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("""{"successPercent":100,"perJob":3}""")]
    [InlineData("""{"successPercent":100,"perMinute":3}""")]
    public void AStartSpanThatAMessageNamesFollowsOutsideTheLimits(string policy)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver, policy);
        // The first steps use up the room for activities. Messages have their own.
        job.Run(Workflow([.. Enumerable.Range(0, 5).Select(static i => Work("Step " + i)),
            .. Enumerable.Range(0, 3).Select(static i => new StartSpan { Name = "Invoice " + i, Activities = { Log("Line " + i) } }),
            new StartSpan { Name = "Without a message", Activities = { Work("Last") } }]));
        var spans = receiver.Spans.ToDictionary(static span => span.Id, static span => span.Name);
        Assert.Equal(["Invoice 0", "Invoice 1", "Invoice 2"], receiver.Logs.Select(log => spans.GetValueOrDefault(log.SpanId!)));
        Assert.DoesNotContain("Without a message", spans.Values);
    }

    [Fact]
    public void MessagesOfParallelBranchesAndLoopsNameTheirOwnSpans()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        Activity Branch(string name) => new ForEach<int>
        {
            DisplayName = name,
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2, 3 }),
            Body = new ActivityAction<int>
            {
                Handler = new Sequence { Activities = { new Delay { Duration = TimeSpan.FromMilliseconds(2) }, Log("From " + name) } }
            }
        };
        job.Run(Workflow(new Parallel { Branches = { Branch("Left"), Branch("Right") } }));

        var spans = receiver.Spans.ToDictionary(static span => span.Id);
        Assert.Equal(6, receiver.Logs.Length);
        Assert.Distinct(receiver.Logs.Select(static log => log.SpanId));
        foreach (var log in receiver.Logs)
        {
            var span = spans[log.SpanId!];
            Assert.Equal(log.Attributes[Names.ActivityInstanceId], span.Attributes[Names.ActivityInstanceId]);
            while (span.Name is not ("Left" or "Right")) span = spans[span.ParentId!];
            Assert.Equal("From " + span.Name, log.Text);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-03")]
    // The caller does not record the trace. The standard SDKs send logs nevertheless.
    [InlineData("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-02")]
    public void WithoutSpansAMessageNamesTheCallerOrNoSpan(string? caller)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        bool sampled = caller?.EndsWith("03", StringComparison.Ordinal) != false;
        using (new Variables(("TRACEPARENT", caller), ("OTEL_TRACES_EXPORTER", sampled ? "none" : null))) job.Run(Workflow(Log("Hello")));
        Assert.All(receiver.Requests, static request => Assert.True(Receiver.IsLogs(request)));
        var log = One(receiver);
        Assert.Equal(caller == null ? (job.Id.ToString("N"), null, 1u) : (caller[3..35], caller[36..52], sampled ? 3u : 2u),
            (log.TraceId, log.SpanId, log.Flags));
        Assert.Equal(job.Id.ToString(), log.Resource[Names.JobKey]);
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void OnlyMessagesThatWereWrittenAreSent()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        var broken = new LogMessage { Level = LogLevel.Error, Message = new InArgument<object>(_ => Throw()) };
        job.Run(Workflow(
            new TryCatch { Try = broken, Catches = { new Catch<Exception> { Action = new() { Handler = Log("Recovered") } } } },
            Log("  "), new LogMessage { Level = LogLevel.Info }, Log(42)));
        Assert.Equal(["Recovered", "42"], receiver.Logs.Select(static log => log.Text));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AMessageCanBeAnyObject(bool arguments, bool exceptions)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        // Both have their own rules for an exception. They do not change what the workflow logs.
        (job.Settings[Keys.CaptureArguments], job.Settings[Keys.CaptureExceptionMessages]) = (arguments, exceptions);
        var table = new System.Data.DataTable { Columns = { "Customer" }, Rows = { { "private" } } };
        job.Run(Workflow(Log(12.5), Log(table), Log(new InvalidOperationException("private"))));
        // The workflow logs the exception on purpose, as it could log only its message.
        Assert.Equal(["12.5", "DataTable(rows: 1; columns: Customer:String)", "System.InvalidOperationException: private"], receiver.Logs.Select(static log => log.Text));
    }

    private static object Throw() => throw new InvalidOperationException("Bad input");

    [Fact]
    public void AFailedJobStillSendsItsMessages()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver, Sampled);
        Assert.Throws<InvalidOperationException>(() => job.Run(Workflow(Log("Before", LogLevel.Error), new Fail())));
        Assert.Equal("Before", One(receiver).Text);
        Assert.Contains(One(receiver).SpanId, receiver.Spans.Select(static span => span.Id));
    }

    [Fact]
    public void ASignedPolicyKeepsMessagesOff()
    {
        using var policy = new PolicyFixture();
        policy.Publish(new Dictionary<string, object> { ["Super.OpenTelemetry.Logs"] = false });
        policy.UseMachine();
        using var receiver = new Receiver();
        using var job = Job(receiver);
        using (new Variables(("SUPER_OPENTELEMETRY_LOGS", "true"))) job.Run(Workflow(Log("private")));
        Assert.DoesNotContain(receiver.Requests, Receiver.IsLogs);
        Assert.NotEmpty(receiver.Spans);
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MessagesPassTheRedactionRules(bool capture)
    {
        const string card = "4111 1111 1111 1111", known = "synthetic-credential";
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.CaptureExceptionMessages] = capture;
        job.Settings[SuperExtensionsSettingKeys.SensitiveTypes] = typeof(TimeoutException).FullName!;
        using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", "x-key=" + known)))
            job.Run(Workflow(Log("Paid with " + card), Log("Sent " + known), Log("""{"password":"hunter2","order":7}"""),
                Log(new NetworkText(known)), Log("Order " + new string('x', 5000)),
                Log(new InvalidOperationException("Sent " + known)), Log(new TimeoutException("hunter2"))));

        var logs = receiver.Logs.Select(static log => log.Text).ToArray();
        Assert.Equal(7, logs.Length);
        Assert.StartsWith("Paid with ", logs[0]);
        Assert.Contains("\"order\":7", logs[2]);
        Assert.InRange(logs[4].Length, 1000, 1100);
        Assert.All(receiver.Requests.Where(Receiver.IsLogs), request =>
        {
            var body = Encoding.UTF8.GetString(request.Body);
            Assert.DoesNotContain(card, body);
            Assert.DoesNotContain(known, body);
            Assert.DoesNotContain("hunter2", body);
        });
    }

    private sealed record NetworkText(string Text)
    {
        public override string ToString() => "Sent " + Text;
    }

    [Theory]
    [InlineData("rule off", """[{"displayName":"Log Message","level":"Off"}]""")]
    [InlineData("rule without arguments", """[{"displayName":"Log Message","level":"Span"}]""")]
    [InlineData("rule for another argument", """[{"displayName":"Log Message","arguments":["Level"]}]""")]
    [InlineData("rule without a list", """[{"displayName":"Log Message","level":"Span+Arguments"}]""")]
    // As for every argument, the first rule of a project ends the permission by default.
    [InlineData("rule for another activity", """[{"type":"Other.Activity","arguments":["Message"]}]""")]
    [InlineData("excluded type", null)]
    [InlineData("excluded depth", null)]
    [InlineData("allow-list", null)]
    [InlineData("private name", null)]
    [InlineData("private container", null)]
    // Private also wins over a rule that allows the message.
    [InlineData("private flag", Permission)]
    [InlineData("container with the private flag", Permission)]
    [InlineData("sensitive argument", null)]
    public void WhateverHidesArgumentsHidesTheMessage(string reason, string? rules)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver, reason switch
        {
            "excluded type" => """{"successPercent":100,"exclude":["UiPath.Core.Activities.*"]}""",
            "excluded depth" => """{"successPercent":100,"maxDepth":1}""",
            _ => null,
        });
        if (rules != null) job.Settings[SuperExtensionsSettingKeys.ActivityRules] = rules;
        if (reason == "allow-list") job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"strict","allowListOnly":true}""";
        if (reason == "sensitive argument") job.Settings[SuperExtensionsSettingKeys.SensitiveNames] = "message";
        var hidden = Log("personal data", name: reason == "private name" ? "Private: note" : "Log Message");
        hidden.Private = reason == "private flag";
        job.Run(Workflow(new Container
        {
            Private = reason == "container with the private flag",
            Body = new Sequence { DisplayName = reason == "private container" ? "Private: case" : "Case", Activities = { hidden } },
        }));
        Assert.Empty(receiver.Logs);
        Assert.NotEmpty(receiver.Spans);
        Assert.DoesNotContain(receiver.Requests, static request => Encoding.UTF8.GetString(request.Body).Contains("personal data"));
    }

    private sealed class Container : NativeActivity
    {
        public bool Private { get; set; }
        public Activity Body { get; set; } = null!;
        protected override void Execute(NativeActivityContext context) => context.ScheduleActivity(Body);
    }

    [Theory]
    [InlineData(ActivityTelemetryLevel.Off, false)]
    [InlineData(ActivityTelemetryLevel.Summary, false)]
    [InlineData(ActivityTelemetryLevel.Errors, false)]
    [InlineData(ActivityTelemetryLevel.Span, false)]
    [InlineData(ActivityTelemetryLevel.SpanWithArguments, true)]
    [InlineData(ActivityTelemetryLevel.Inherit, true)]
    public void ACaptureLevelAppliesToTheMessagesInItsScope(ActivityTelemetryLevel level, bool sent)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        // With these two the text could also leave in the spans of the activity and of its expression.
        job.Settings[Keys.CaptureArguments] = job.Settings[SuperExtensionsSettingKeys.CaptureOutputArguments] = true;
        var scope = new SetCaptureLevel { Level = level, Body = new() { Handler = new Sequence { Activities = { Log("personal data") } } } };
        job.Run(Workflow(Log("Before"), scope, Log("After")));
        Assert.Equal(sent ? ["Before", "personal data", "After"] : ["Before", "After"], receiver.Logs.Select(static log => log.Text));
        Assert.Equal(sent, receiver.Requests.Any(static request => Encoding.UTF8.GetString(request.Body).Contains("personal data")));
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void AnAllowListCanPermitTheMessage()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"strict","allowListOnly":true}""";
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = Permission;
        job.Run(Workflow(Log("Hello", LogLevel.Error)));
        // The level is no free text, so it needs no permission.
        Assert.Equal(("Hello", 17), (One(receiver).Text, One(receiver).Severity));
    }

    [Theory]
    [InlineData("""{"successPercent":100,"perJob":5}""")]
    [InlineData("""{"successPercent":100,"perMinute":5}""")]
    public void AJobHasALimitWithOneWarning(string policy)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver, policy);
        job.Settings[Keys.MinimumLogLevel] = "Warn";
        // Messages that would not leave anyway do not count. Neither do empty ones.
        job.Run(Workflow([.. Enumerable.Range(0, 20).Select(static i => Log("Quiet " + i)),
            .. Enumerable.Range(0, 20).Select(static _ => Log("  ", LogLevel.Warn)),
            .. Enumerable.Range(0, 20).Select(static i => Log("Line " + i, LogLevel.Warn))]));
        Assert.Equal(["Line 0", "Line 1", "Line 2", "Line 3", "Line 4"], receiver.Logs.Select(static log => log.Text));
        Assert.Contains("volume policy", Assert.Single(job.Warnings, static text => text.Contains("SUPER-D057")));
    }

    [Fact]
    public async Task EachPartOfASuspendedJobSendsItsMessages()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver, Sampled);
        static Activity Definition() => Workflow(Log("First"), new WaitForSignal(), Log("Second"));
        var store = new MemoryInstanceStore();
        var id = await SuspendedJobTests.Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        Assert.Equal("First", One(receiver).Text);
        await SuspendedJobTests.Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);

        Assert.Equal(["First", "Second"], receiver.Logs.Select(static log => log.Text));
        Assert.Equal(receiver.Spans.Where(static span => span.Kind == 2).Select(static span => span.Id), receiver.Logs.Select(static log => log.SpanId));
        Assert.All(receiver.Logs, log => Assert.Equal(job.Id.ToString("N"), log.TraceId));
    }

    [Fact]
    public async Task ConcurrentJobsKeepTheirMessagesApart()
    {
        using var receiver = new Receiver();
        var jobs = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() =>
        {
            using var job = Job(receiver, Sampled);
            // Not the job key as the text. Its random digits can look like a card number, which the redaction masks.
            job.Run(Workflow([.. Enumerable.Repeat(0, 25).Select(_ => Log("Job " + i))]));
            Assert.Empty(job.Warnings);
            return job.Id;
        })));
        Assert.Equal(jobs.SelectMany(static (id, i) => Enumerable.Repeat((id.ToString("N"), id.ToString(), "Job " + i), 25)).Order(),
            receiver.Logs.Select(static log => (log.TraceId, (string)log.Resource[Names.JobKey], log.Text)).Order());
    }

    [Theory]
    [InlineData(400)]
    [InlineData(0)]
    public void AFailedDeliveryIsReportedWithoutTheText(int status)
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        receiver.Answer = index => status == 0 ? Receiver.Reply(200, [0x0A, 0x02, 0x08, 0x01]) : Receiver.Reply(status);
        using (new Variables(("OTEL_TRACES_EXPORTER", "none"))) job.Run(Workflow(Log("private")));
        var warning = Assert.Single(job.Warnings, static text => text.Contains("SUPER-D009") && text.Contains("log messages"));
        Assert.Contains(status == 0 ? "rejected some of its log messages" : "HTTP 400", warning);
        Assert.DoesNotContain(job.Robot.Messages, static text => text.Contains("private"));
    }

    [Fact]
    public void AStuckCollectorHoldsTheJobForOneTimeoutOnly()
    {
        using var receiver = new Receiver { Answer = static _ => Receiver.Silence };
        using var job = Job(receiver);
        job.Settings[Keys.FlushTimeoutSeconds] = 1;
        var time = Stopwatch.StartNew();
        job.Run(Workflow(Log("Hello")));
        Assert.True(time.Elapsed < Limit);
        Assert.Contains(job.Warnings, static text => text.Contains("Unsent log messages may be lost."));
    }

    [Fact]
    public void ARunWaitsForItsMessagesIfTheHostKeepsTheExtension()
    {
        using var receiver = new Receiver();
        var settings = new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address, [Keys.Logs] = true });
        using var _ = new Variables(("OTEL_TRACES_EXPORTER", "none"), ("OTEL_METRICS_EXPORTER", "none"));
        using var supplied = new OpenTelemetryExtension(settings);
        var root = Log("Hello");
        new WorkflowInvoker(root).UseSuperExtensions(root, [supplied]).Invoke(Limit);
        Assert.Equal("Hello", One(receiver).Text);
    }

    [Fact]
    public void AMessageBeforeSuperInitializeStaysOut()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Run(new Sequence { DisplayName = "Main", Activities = { Log("Early"), Initialize(), Log("Late") } });
        Assert.Equal("Late", One(receiver).Text);
    }

    [Fact]
    public void LogsCanHaveTheirOwnAddress()
    {
        using var traces = new Receiver();
        using var logs = new Receiver();
        using var job = Job(traces);
        using (new Variables(("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", logs.Address + "/own/v1/logs"), ("OTEL_EXPORTER_OTLP_LOGS_HEADERS", "x-key=logs")))
            job.Run(Workflow(Log("Hello")));
        Assert.Equal("Hello", One(logs).Text);
        Assert.All(logs.Requests, static request => Assert.Equal(("/own/v1/logs", "logs"), (request.Path, request.Headers["x-key"])));
        Assert.NotEmpty(traces.Spans);
        Assert.All(traces.Requests, static request => Assert.False(request.Headers.ContainsKey("x-key")));
    }

    [Fact]
    public void ABackendWithoutLogsSaysSo()
    {
        using var receiver = new Receiver();
        using var job = Job(receiver);
        job.Settings[Keys.Preset] = "Splunk Observability";
        using (new Variables(("SUPER_OPENTELEMETRY_API_KEY", "synthetic"))) job.Run(Workflow(Log("Hello")));
        Assert.Empty(receiver.Logs);
        Assert.NotEmpty(receiver.Requests);
        Assert.Contains("OpenTelemetry sends no logs. Splunk Observability accepts only traces and metrics over OTLP.",
            Assert.Single(job.Warnings, static text => text.Contains("SUPER-D021")));
    }
}

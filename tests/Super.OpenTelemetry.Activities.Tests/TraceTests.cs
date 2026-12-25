using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.TestFixtures;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;
using Names = Super.Extensions.TelemetryConventions;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class TraceTests
{
    private const string BadInput = "System.InvalidOperationException";

    private static Activity Loop(string name) => new ForEach<int>
    {
        DisplayName = name,
        Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2, 3 }),
        Body = new ActivityAction<int>
        {
            Handler = new Sequence
            {
                DisplayName = "Body",
                Activities = { new Delay { Duration = TimeSpan.FromMilliseconds(2) }, Work("Step") }
            }
        }
    };

    private static Activity Recover(Activity step) => new TryCatch
    {
        DisplayName = "Recover",
        Try = step,
        Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = Work("Handler") } } }
    };

    /// <summary>Check the shape of a trace and return its job span.</summary>
    private static ReceivedSpan AssertOneTrace(IReadOnlyCollection<ReceivedSpan> spans)
    {
        Assert.Matches("^(?!0{32})[0-9a-f]{32}$", Assert.Single(spans.Select(span => span.TraceId).Distinct()));
        var byId = spans.ToDictionary(span => span.Id);
        Assert.All(byId.Keys, id => Assert.Matches("^(?!0{16})[0-9a-f]{16}$", id));
        var job = Assert.Single(spans, span => span.ParentId == null);
        Assert.Equal(2, job.Kind);
        foreach (var span in spans)
        {
            Assert.NotEmpty(span.Name);
            Assert.True(span.Start <= span.End);
            if (span == job) continue;
            Assert.Equal(1, span.Kind);
            var parent = byId[span.ParentId!];
            Assert.True(parent.Start <= span.Start && parent.End >= span.End, $"{span.Name} is outside {parent.Name}");
        }
        return job;
    }

    /// <summary>
    /// Run a job with parallel loops and a handled fault, then compare its trace with the runtime's own records.
    /// </summary>
    /// <param name="receive">Returns what the collector has, given the expected number of spans.</param>
    internal static void AssertSampleJob(TestJob job, Func<int, ReceivedSpan[]> receive)
    {
        var raw = new RawRecords();
        // Both branches run the same definitions at the same time.
        job.Run(Workflow(
            new Parallel { DisplayName = "Both", Branches = { Loop("Left"), Loop("Right") } },
            Recover(new Sequence { DisplayName = "Inner", Activities = { new Fail() } }),
            Work("Last")), raw);
        Assert.Empty(job.Warnings);

        var spans = receive(raw.Ended.Count + 1);
        var root = AssertOneTrace(spans);
        Assert.Equal(job.Id.ToString("N"), root.TraceId);
        Assert.Equal("Order entry", root.Name);
        Assert.Equal(0, root.Status);

        var byInstance = spans.Where(span => span.Id != root.Id).ToDictionary(span => (string)span.Attributes[Names.ActivityInstanceId]);
        Assert.Equal(raw.Ended.Keys.Order(), byInstance.Keys.Order());
        foreach (var (instance, record) in raw.Ended)
        {
            var span = byInstance[instance];
            Assert.Equal(raw.Parents[instance] is { } parent ? byInstance[parent].Id : root.Id, span.ParentId);
            Assert.Equal(record.Activity.Name, span.Name);
            Assert.Equal(record.State, span.Attributes[Names.ActivityState]);
            Assert.Equal((ulong)(record.EventTime - DateTime.UnixEpoch).Ticks * 100, span.End);
            Assert.Equal(record.State == "Faulted" ? 2 : 0, span.Status);
        }
        Assert.Equal(6, spans.Count(span => span.Name == "Body"));
        var fault = Assert.Single(spans.Single(span => span.Name == "Fail").Events);
        Assert.Equal(("exception", BadInput), (fault.Get<string>("name"), fault.Attributes[Names.ExceptionType]));

        Assert.All(spans, span =>
        {
            Assert.Equal("Order entry", span.Resource["service.name"]);
            Assert.Equal(job.Id.ToString(), span.Resource[Names.JobKey]);
            Assert.Equal("M.Super.OpenTelemetry.Activities", span.Scope.Get<string>("name"));
            Assert.Equal((TelemetrySchema.Url, TelemetrySchema.Url), span.SchemaUrls);
        });
    }

    [Fact]
    public void AJobIsOneTraceWithTheNestingThatTheRuntimeRecorded()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        AssertSampleJob(job, _ => receiver.Spans);
        Assert.All(receiver.Requests, request => Assert.Equal("/v1/traces", request.Path));
    }

    [Fact]
    public void TheJobSpanNamesThePolicyOfTheOperator()
    {
        using var policy = new PolicyFixture();
        policy.Publish(new { }, version: 23);
        policy.UseMachine();
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(Work("Step")));
        var root = AssertOneTrace(receiver.Spans);
        Assert.Equal(("central", 23L), (root.Attributes[TelemetryConventions.PolicyId], root.Attributes[TelemetryConventions.PolicyVersion]));
        Assert.Equal(64, Assert.IsType<string>(root.Attributes[TelemetryConventions.PolicySha256]).Length);
    }

    [Fact]
    public void TheDefaultSelectionSendsASmallCompleteTrace()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        job.Run(Workflow(Enumerable.Range(0, 50).Select(i => Work($"Step {i}")).Prepend(Loop("Loop")).ToArray()));

        // The ten slowest activities, their ancestors, the root activity and the job.
        var root = AssertOneTrace(receiver.Spans);
        Assert.InRange(receiver.Spans.Length, 12, 20);
        Assert.Equal("Main", receiver.Spans.Single(span => span.ParentId == root.Id).Name);
        Assert.DoesNotContain(receiver.Spans, span => span.Name == "Body");
    }

    [Fact]
    public void AHiddenScopeLeavesACompleteTrace()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        static SetCaptureLevel Scope(ActivityTelemetryLevel level, params Activity[] steps)
        {
            var body = new Sequence { DisplayName = "Steps of " + level };
            foreach (var step in steps) body.Activities.Add(step);
            return new() { DisplayName = level.ToString(), Level = level, Body = new ActivityAction { Handler = body } };
        }
        job.Run(Workflow(new Parallel
        {
            DisplayName = "Both",
            Branches =
            {
                Scope(ActivityTelemetryLevel.Off, Loop("Quiet"), Scope(ActivityTelemetryLevel.Span, Work("Shown"))),
                Loop("Loud")
            }
        }, Work("After")));
        Assert.Empty(job.Warnings);

        var spans = receiver.Spans;
        AssertOneTrace(spans);
        Assert.DoesNotContain(spans, span => span.Name is "Quiet" or "Steps of Off");
        Assert.Equal(3, spans.Count(span => span.Name == "Step"));
        Assert.Single(spans, span => span.Name == "After");
        // The hidden ancestors are left out. The span moves up to the scope, which has the outer level.
        var shown = spans.Single(span => span.Name == "Shown");
        Assert.Equal("Steps of Span", spans.Single(span => span.Id == shown.ParentId).Name);
        var steps = spans.Single(span => span.Name == "Steps of Span");
        Assert.Equal("Off", spans.Single(span => span.Id == steps.ParentId).Name);
    }

    [Fact]
    public void TheProcessOverrideSelectsSpansOnTheNextRun()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var root = Workflow(Work("Step"));
        try
        {
            Environment.SetEnvironmentVariable("SUPER_EXTENSIONS_CAPTURE_LEVEL", "Off");
            job.Run(root);
            Assert.DoesNotContain(receiver.Spans, span => span.Name == "Step");
            Environment.SetEnvironmentVariable("SUPER_EXTENSIONS_CAPTURE_LEVEL", null);
            job.Run(root);
        }
        finally { Environment.SetEnvironmentVariable("SUPER_EXTENSIONS_CAPTURE_LEVEL", null); }
        Assert.Single(receiver.Spans, span => span.Name == "Step");
    }

    [Fact]
    public void AHandledFaultIsAnErrorOnlyWhereItStarted()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(Recover(new Sequence { DisplayName = "Inner", Activities = { new Fail() } })));

        // The specification leaves a successful span unset. Backends show it as not failed.
        var spans = receiver.Spans;
        var root = AssertOneTrace(spans);
        Assert.False(root.HasStatus);
        Assert.Equal("Closed", root.Attributes[Names.RunOutcome]);
        var failed = Assert.Single(spans, span => span.HasStatus);
        Assert.Equal(("Fail", 2, null), (failed.Name, failed.Status, failed.StatusMessage));
        Assert.Equal(true, failed.Attributes[Names.FaultHandled]);
        Assert.Equal("System", failed.Attributes[Names.FaultKind]);
        Assert.Equal(BadInput, failed.Attributes[Names.ErrorType]);
        var fault = Assert.Single(spans.SelectMany(span => span.Events));
        Assert.Same(fault, Assert.Single(failed.Events));
        Assert.Equal(new() { [Names.ExceptionType] = BadInput }, fault.Attributes);
        Assert.InRange(fault.Get<ulong>("time_unix_nano"), failed.Start, root.End);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"successPercent":0,"slowest":0}""")]
    public void TheJobSpanHasTheRunSummary(string? policy)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address, summary: true);
        if (policy != null) job.Settings[SuperExtensionsSettingKeys.VolumePolicy] = policy;
        var raw = new RawRecords();
        job.Run(Workflow(Loop("Loop"), Recover(new Fail())), raw);
        Assert.Empty(job.Warnings);

        var root = AssertOneTrace(receiver.Spans);
        using var json = JsonDocument.Parse((string)root.Attributes[Names.RunSummary]);
        var summary = json.RootElement;
        // The counts are the same whether the spans of the activities were sent or not.
        long Count(string group, string name) => summary.GetProperty(group).GetProperty(name).GetInt64();
        Assert.Equal(raw.Ended.Count, Count("activities", "executed"));
        Assert.Equal(((long)raw.Ended.Count, 1L, 0L, 0L), (root.Attributes[Names.RunActivitiesExecuted], root.Attributes[Names.RunActivitiesFaulted],
            root.Attributes[Names.RunActivitiesCanceled], root.Attributes[Names.RunActivitiesRetried]));
        Assert.Equal((1L, 0L), (root.Attributes[Names.RunExceptionsHandled], root.Attributes[Names.RunExceptionsUnhandled]));
        Assert.Equal((0L, 0L), (root.Attributes[Names.RunSinksDropped], root.Attributes[Names.RunSinksFailed]));
        Assert.DoesNotContain(Names.RunTransactionsSuccessful, root.Attributes.Keys);
        Assert.Equal(root.TraceId, summary.GetProperty("traceId").GetString());
        // Every span except the job itself had left before the summary was written.
        var sink = Assert.Single(summary.GetProperty("health").GetProperty("sinks").EnumerateArray());
        Assert.Equal(receiver.Spans.Length - 1, sink.GetProperty("exported").GetInt32());
        Assert.Equal(0, sink.GetProperty("pending").GetInt32());
    }

    [Fact]
    public void AnUnhandledFaultFailsTheJobAndHasOneExceptionEvent()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        Assert.Throws<InvalidOperationException>(() =>
            job.Run(Workflow(Work("First"), new Sequence { DisplayName = "Inner", Activities = { new Fail() } })));

        var root = AssertOneTrace(receiver.Spans);
        Assert.Equal((2, BadInput, "Faulted"), (root.Status, root.Attributes[Names.ErrorType], root.Attributes[Names.RunOutcome]));
        Assert.Equal(["Fail", "Inner", "Main", "Order entry"],
            receiver.Spans.Where(span => span.Status == 2).Select(span => span.Name).Order());
        Assert.Equal("Fail", Assert.Single(receiver.Spans, span => span.Events.Length > 0).Name);
    }

    [Fact]
    public void AStepThatNeverRanDoesNotLookLikeWork()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var raw = new RawRecords();
        job.Run(Workflow(
            new Parallel { DisplayName = "Race", CompletionCondition = true, Branches = { Work("Winner"), Work("Unreached") } },
            Recover(new WriteMessage { DisplayName = "Broken input", Message = new InArgument<string>(_ => Unreadable()) })), raw);

        var spans = receiver.Spans;
        AssertOneTrace(spans);
        Assert.Contains(raw.Ended.Values, record => record.Activity.Name == "Unreached");
        Assert.DoesNotContain(spans, span => span.Name == "Unreached");
        var step = Assert.Single(spans, span => span.Attributes.ContainsKey(Names.ActivityStarted));
        Assert.Equal(("Broken input", 2, "System.FormatException"), (step.Name, step.Status, step.Attributes[Names.ErrorType]));
        Assert.Equal(false, step.Attributes[Names.ActivityStarted]);
    }

    private static string Unreadable() => throw new FormatException();

    [Fact]
    public void TextFromTheJobNeedsAnOptInAndIsFiltered()
    {
        static Activity Steps() => Workflow(Work("Pay", "Card 4111111111111111"),
            Recover(new Fail(new InvalidOperationException("Card 4111111111111111 declined")) { DisplayName = "Fail" }));
        ReceivedSpan[] Spans(bool optIn)
        {
            using var receiver = new Receiver();
            using var job = new TestJob(receiver.Address);
            if (optIn) job.Settings[Keys.CaptureArguments] = job.Settings[Keys.CaptureExceptionMessages] = true;
            job.Run(Steps());
            return receiver.Spans;
        }

        var spans = Spans(optIn: false);
        Assert.DoesNotContain(spans, span => span.Attributes.Keys.Any(key => key.StartsWith(Names.ArgumentPrefix, StringComparison.Ordinal)));
        var failed = spans.Single(span => span.Name == "Fail");
        Assert.Null(failed.StatusMessage);
        Assert.DoesNotContain(Names.ExceptionMessage, Assert.Single(failed.Events).Attributes.Keys);

        spans = Spans(optIn: true);
        Assert.Equal("Card 411111******1111", spans.Single(span => span.Name == "Pay").Attributes[Names.ArgumentPrefix + "Message"]);
        failed = spans.Single(span => span.Name == "Fail");
        Assert.Equal("Card 411111******1111 declined", failed.StatusMessage);
        Assert.Equal("Card 411111******1111 declined", Assert.Single(failed.Events).Attributes[Names.ExceptionMessage]);
    }

    private const string Headers = "x-key=synthetic%2Dcredential,authorization=Bearer%20synthetic-token,x-tenant=7";

    [Theory]
    [InlineData(Keys.CaptureArguments, Headers)]
    [InlineData(Keys.CaptureArguments, "synthetic-credential")]
    [InlineData(Keys.CaptureArguments, "Bearer synthetic-token")]
    [InlineData(Keys.CaptureArguments, "synthetic-token")]
    [InlineData(Keys.CaptureExceptionMessages, Headers)]
    [InlineData(Keys.CaptureExceptionMessages, "synthetic-credential")]
    [InlineData(Keys.CaptureExceptionMessages, "synthetic-token")]
    public void CapturedTextNeverHoldsACredentialThatSuperResolved(string optIn, string credential)
    {
        const string withheld = "Configuration details withheld.";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[optIn] = true;
        using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", Headers)))
            job.Run(Workflow(Work("Count", "Sent 7 invoices"), Work("Log", "Sent " + credential), Recover(new Throw
            {
                DisplayName = "Fail",
                Exception = new InArgument<Exception>(_ => new InvalidOperationException("Refused " + credential))
            })));

        var spans = receiver.Spans;
        AssertOneTrace(spans);
        object? Message(string name) => spans.Single(span => span.Name == name).Attributes.GetValueOrDefault(Names.ArgumentPrefix + "Message");
        var failed = spans.Single(span => span.Name == "Fail");
        bool arguments = optIn == Keys.CaptureArguments;
        Assert.Equal(arguments ? withheld : null, Message("Log"));
        // A header as short as the tenant's number protects nothing.
        Assert.Equal(arguments ? "Sent 7 invoices" : null, Message("Count"));
        Assert.Equal(arguments ? null : withheld, failed.StatusMessage);
        // The exception is also an input here. Its text has a switch of its own.
        Assert.DoesNotContain(Names.ArgumentPrefix + "Exception", failed.Attributes.Keys);
        Assert.DoesNotContain("synthetic-", string.Join(' ', spans.SelectMany(span =>
            span.Attributes.Values.Concat(span.Events.SelectMany(fault => fault.Attributes.Values)).Append(span.StatusMessage))));
    }

    // Super did not resolve these values. Only their format shows what they are.
    [Fact]
    public void ARecognizedCredentialNeverReachesATrace()
    {
        string token = "glpat-" + new string('x', 20);
        const string login = "Server=db;User Id=orders;Password=synthetic;Encrypt=true";
        const string safe = "Server=db;User Id=orders;Password=[redacted];Encrypt=true";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.CaptureArguments] = job.Settings[Keys.CaptureExceptionMessages] = true;
        job.Run(Workflow(Work("Upload " + token, login), Recover(new Fail(new InvalidOperationException(login)) { DisplayName = "Fail" })));

        var spans = receiver.Spans;
        AssertOneTrace(spans);
        Assert.Equal(safe, spans.Single(span => span.Name == "Upload [redacted]").Attributes[Names.ArgumentPrefix + "Message"]);
        var failed = spans.Single(span => span.Name == "Fail");
        Assert.Equal(safe, failed.StatusMessage);
        Assert.Equal(safe, Assert.Single(failed.Events).Attributes[Names.ExceptionMessage]);
    }

    [Fact]
    public void VariablesOfTheProcessOverrideProjectSettings()
    {
        using var project = new Receiver();
        using var process = new Receiver();
        using var job = new TestJob(project.Address);
        job.Settings[Keys.ServiceName] = "project";
        using (new Variables(("OTEL_EXPORTER_OTLP_ENDPOINT", process.Address + "/otlp"), ("OTEL_SERVICE_NAME", "process"),
            ("OTEL_RESOURCE_ATTRIBUTES", "deployment.environment.name=test"), ("OTEL_EXPORTER_OTLP_HEADERS", "x-key=synthetic"),
            ("OTEL_EXPORTER_OTLP_COMPRESSION", "none")))
            job.Run(Workflow(Work("Step")));

        Assert.Empty(project.Requests);
        Assert.All(process.Requests, request =>
        {
            Assert.Equal("/otlp/v1/traces", request.Path);
            Assert.Equal("synthetic", request.Headers["x-key"]);
            Assert.DoesNotContain("Content-Encoding", request.Headers.Keys);
        });
        var root = AssertOneTrace(process.Spans);
        Assert.Equal(("process", "test"), (root.Resource["service.name"], root.Resource["deployment.environment.name"]));

        // The next job in the same process reads its own environment.
        job.Run(Workflow(Work("Step")));
        Assert.Equal("project", AssertOneTrace(project.Spans).Resource["service.name"]);
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true")]
    [InlineData("SUPER_DISABLED_EXTENSIONS", "Super.OpenTelemetry.Activities.OpenTelemetryExtension")]
    [InlineData("OTEL_SDK_DISABLED", "true")]
    [InlineData("OTEL_TRACES_EXPORTER", "none")]
    [InlineData("SUPER_OPENTELEMETRY_ENABLED", "false")]
    [InlineData(null, null)]
    public void ASwitchedOffSinkOpensNoConnection(string? variable, string? value)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var seen = new List<SuperStatus>();
        if (variable == null) job.Settings[Keys.Enabled] = false;
        using (variable == null ? null : new Variables((variable, value)))
        {
            job.Run(Workflow(Work("Step"), Recover(new Fail()), ReadStatus(seen, status => new GetSuperStatus { Status = status })));

            // A host's own instance follows the same switches.
            using var supplied = new OpenTelemetryExtension(new ProjectSettings(job.Settings));
            var root = Workflow(Work("Step"));
            root.Activities.RemoveAt(0);
            new WorkflowInvoker(root).UseSuperExtensions(root, [supplied]).Invoke(Limit);
        }
        Assert.Empty(receiver.Requests);
        Assert.Empty(Assert.Single(seen).Sinks);
        Assert.DoesNotContain(job.Warnings, message => message.Contains("OpenTelemetry"));
    }
}

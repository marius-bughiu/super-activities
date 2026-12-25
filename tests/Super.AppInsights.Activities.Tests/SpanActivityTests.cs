using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using System.Text.Json;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using static Super.AppInsights.Activities.Tests.TransactionJob;
using Activity = System.Activities.Activity;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities.Tests;

/// <summary>The conversion of the run's shared spans and the identity of the items that the sink sends.</summary>
public sealed class SpanActivityTests
{
    // The name of this computer as a pattern inside JSON.
    private static string MachinePattern =>
        System.Text.RegularExpressions.Regex.Escape(Environment.MachineName).Replace("\\", "\\\\");

    private static string Connection => $"InstrumentationKey={Guid.NewGuid()}";

    // Keeps the run's spans as another trace exporter receives them.
    private sealed class Recorder(Action<ExtensionExecutionContext>? closed = null) : ISpanSink
    {
        internal List<SpanRecord> Spans { get; } = [];
        public string Name => "Recorder";
        public bool AppliesTo(Activity activity) => closed != null;
        public void OnActivityClosed(ExtensionExecutionContext context) => closed?.Invoke(context);
        bool ISpanSink.AcceptsSpans => true;
        void ISpanSink.OnSpan(SpanRecord span) => Spans.Add(span);
        void ISpanSink.FlushSpans() { }
    }

    private static Received[] Items(TestIngestion receiver) => receiver.Events.Select(item => Received.Parse(item.GetRawText())).ToArray();

    private static void Run(Activity root, params IActivityExtension[] extensions) =>
        new WorkflowInvoker(root).UseSuperExtensions(root, extensions, projectSettings: new Settings(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""",
        })).Invoke(WorkflowTestHost.Timeout);

    // An update of the diagnostics library that renames these private members must fail here first.
    [Fact]
    public void TheLoadedDiagnosticsLibraryAcceptsTheIdsOfTheTree() => Assert.True(SpanActivity.Supported);

    [Fact]
    public void ItemsHaveTheSameIdsAsInEveryOtherTraceExporter()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        using var listener = new ActivityListener
        {
            ShouldListenTo = static _ => true,
            Sample = static (ref ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = static activity => Assert.Fail("The host's own tracing saw " + activity.DisplayName),
        };
        ActivitySource.AddActivityListener(listener);
        var recorder = new Recorder();
        Run(new Sequence { DisplayName = "Main", Activities = { Work("First"), new Sequence { Activities = { Work("Second") } } } },
            extension, recorder);

        var items = Items(receiver).Where(item => item.Kind is "RequestData" or "RemoteDependencyData");
        Assert.Equal(5, recorder.Spans.Count);
        Assert.Equal(recorder.Spans.Select(span => (span.TraceId, span.SpanId, span.ParentSpanId, span.Name)).Order(),
            items.Select(item => (item.Operation!, item.Id, item.Parent, item.Name)).Order());
    }

    [Fact]
    public void AnUnknownDiagnosticsLibraryFallsBackToLegacyEventsWithAWarning()
    {
        SpanActivity.Supported = false;
        try
        {
            var executor = TestRobot.Create(WorkflowTestHost.Folder, new Settings(new()
            {
                [AppInsightsSettingKeys.InstrumentationKey] = Connection + ";IngestionEndpoint=http://127.0.0.1:9/",
                [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"*","level":"Off"}]""",
            }));
            var invoker = new WorkflowInvoker(new SuperInitialize());
            invoker.Extensions.Add(executor);
            invoker.Invoke(WorkflowTestHost.Timeout);
            Assert.Contains(AppInsightsActivityExtension.NoSpans, Assert.Single(((TestRobot)executor).Problems).Message);

            using var receiver = new TestIngestion();
            using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
            using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
            Run(Work("Save"), extension);
            Assert.Equal("Save", Received.Parse(receiver.Single("EventData").GetRawText())["ActivityName"]);
        }
        finally { SpanActivity.Supported = true; }
    }

    // The queue of a consumer span is a messaging attribute. It must not turn the step into another request.
    [Fact]
    public void AQueueConsumerStaysADependencyWithLinks()
    {
        const string trace = "11111111111111111111111111111111", span = "2222222222222222";
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        var run = new RunContext(Guid.NewGuid(), new RunMetadata(), ValueRedaction.Default);
        var start = DateTime.UtcNow;
        sender.TrackSpan(SpanActivity.Convert(new SpanRecord(run, "3333333333333333", run.Trace.SpanId, "process Orders", start, start)
        {
            IsConsumer = true,
            Links = [new(new TraceContext(trace, span, 1))],
            Attributes =
            [
                new(Names.MessagingSystemName, "uipath_orchestrator"), new(Names.MessagingOperationType, "process"),
                new(Names.MessagingDestinationName, "Orders"), new(Names.MessagingMessageId, "42"), new(Names.ActivityStarted, false),
            ],
            Fault = new("System.Exception", FaultKind.Business, start, Handled: null, Message: " "),
        }, new AppInsightsSettings { CaptureExceptionMessages = true }, CloudRole.Of(run), out _), CloudRole.Of(run));
        sender.Flush();

        var item = Received.Parse(receiver.Single("RemoteDependencyData").GetRawText());
        Assert.Equal("InProc", item.Data.GetProperty("type").GetString());
        Assert.Equal("process Orders", item.Name);
        Assert.Contains(trace, item["_MS.links"]);
        Assert.Contains(span, item["_MS.links"]);
        Assert.Equal("uipath_orchestrator", item[Names.MessagingSystemName]);
        Assert.Equal("Orders", item[Names.QueueName]);
        Assert.Equal("42", item[Names.MessagingMessageId]);
        Assert.Equal("false", item[Names.ActivityStarted]);
        Assert.StartsWith("unknown_service:", item.Role.Item1);

        var exception = Received.Parse(receiver.Single("ExceptionData").GetRawText());
        Assert.Equal(SpanActivity.NoMessage, exception.Data.GetProperty("exceptions")[0].GetProperty("message").GetString());
        Assert.Null(exception[Names.FaultHandled]);
        Assert.Null(exception[Names.ActivityDisplayName]);
    }

    [Fact]
    public void AnEventFromACallbackBelongsToItsRunAndOneOutsideToNone()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        extension.TrackCustomEvent("Outside", null);
        extension.Flush();
        Run(Work("Save"), extension, new Recorder(context => extension.TrackCustomEvent("Inside", null)));

        var items = Items(receiver);
        var request = Assert.Single(items, item => item.Kind == "RequestData");
        var inside = Assert.Single(items, item => item is { Kind: "EventData", Name: "Inside" });
        Assert.Equal((request.Operation, request.Id), (inside.Operation, inside.Parent));
        var outside = Assert.Single(items, item => item is { Kind: "EventData", Name: "Outside" });
        Assert.Null(outside.Operation);
        Assert.Equal(request.Role, outside.Role);
    }

    // The event's own policy also applies to its role, even where the policy of an earlier run allowed the name.
    [Theory]
    [InlineData("mask", "[redacted]", false)]
    [InlineData("mask", "[redacted]", true)]
    [InlineData("drop", "unknown", false)]
    public void AnEventOutsideARunDoesNotNameAWithheldComputer(string mode, string expected, bool afterRun)
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = AppInsights.CreateFromProjectSettings(new Settings(new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = $$"""{"id":"names","mode":"{{mode}}","patterns":["{{MachinePattern}}"]}""",
        }), sender);
        if (afterRun) Run(Work("Save"), extension);
        extension.TrackCustomEvent("Outside", null);
        extension.TrackCustomEvent("Again", null);
        extension.Flush();

        var events = Items(receiver).Where(item => item.Kind == "EventData").ToArray();
        Assert.Equal(["Outside", "Again"], events.Select(item => item.Name));
        Assert.All(events, item =>
        {
            Assert.Equal(expected, item.Role.Item2);
            Assert.StartsWith("unknown_service:", item.Role.Item1);
            Assert.DoesNotContain($"\"{Environment.MachineName}\"", item.Raw);
        });
    }

    // An activity that calls the extension with the rules of its run gets no other process than the items around it.
    [Fact]
    public void AnEventOutsideARunKeepsTheRoleInUseIfItsPolicyAllowsIt()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        var robot = TestRobot.Create(".");
        ((TestRobot)robot).Publish(ProcessName);
        var run = new RunContext(Guid.NewGuid(), new RunMetadata { Job = JobInformation.Read(robot) }, ValueRedaction.Default);
        sender.TrackEvent("Inside", new Dictionary<string, string>(), null, new(CloudRole.Of(run)));
        extension.TrackCustomEvent("Outside", null);
        extension.Flush();
        Assert.All(Items(receiver), item => Assert.Equal((ProcessName, Environment.MachineName, "1.2.3"), item.Role));
    }

    // Azure needs a value for success. The code tells an unfinished part of a job from a finished job.
    [Theory]
    [InlineData("unload", true, "Unfinished", null)]
    [InlineData("abort", false, "Aborted", "Aborted")]
    public async Task ARequestSaysHowAnInterruptedJobEnded(string how, bool success, string code, string? outcome)
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        var root = new Sequence { DisplayName = "Main", Activities = { Work("Before"), new WaitForSignal { DisplayName = "Wait" } } };
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root) { InstanceStore = new MemoryInstanceStore() }.UseSuperExtensions(root, [extension],
            projectSettings: new Settings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""" }));
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => ended.TrySetResult();
        app.Aborted = _ => ended.TrySetResult();
        app.Run(WorkflowTestHost.Timeout);
        await idle.Task.WaitAsync(WorkflowTestHost.Timeout);
        if (how == "unload") app.Unload(WorkflowTestHost.Timeout);
        else app.Abort("Stop");
        await ended.Task.WaitAsync(WorkflowTestHost.Timeout);
        // Waits for the end of the run's own flush.
        extension.Dispose();
        await extension.DeliveryCompletion.WaitAsync(WorkflowTestHost.Timeout);

        var request = Received.Parse(receiver.Single("RequestData").GetRawText());
        Assert.Equal((success, code, outcome), (request.Success, Code(request), request[Names.RunOutcome]));
        // Only a part that can continue says so.
        Assert.Equal(how == "unload" ? ("1", "true") : (null, null), (request[Names.RunSegment], request[Names.RunSuspended]));
        var steps = receiver.All("RemoteDependencyData").Select(item => Received.Parse(item.GetRawText()));
        Assert.Equal([("Before", "Closed"), ("Main", "Executing"), ("Wait", "Executing")],
            steps.Select(item => (item.Name, item.Data.GetProperty("resultCode").GetString()!)).Order());
    }

    [Fact]
    public async Task EachPartOfASuspendedJobLinksToTheOneBefore()
    {
        using var receiver = new TestIngestion();
        var store = new MemoryInstanceStore();
        Guid? id = null;
        for (int part = 0; part < 3; part++)
        {
            // Every part has its own host, definition and exporter, as on different Robots.
            using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
            using var extension = new AppInsightsActivityExtension(new AppInsightsSettings { UseVersionedDimensions = true }, sender);
            var root = new Sequence
            {
                DisplayName = "Main",
                Activities =
                {
                    new WaitForSignal { DisplayName = "Wait" }, new WaitForSignal { DisplayName = "Wait again" },
                    new TrackEvent { EventName = "Paid" },
                },
            };
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var app = new WorkflowApplication(root) { InstanceStore = store }.UseSuperExtensions(root, [extension, new RunSummaryExtension()],
                projectSettings: new Settings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""" }));
            app.PersistableIdle = _ => PersistableIdleAction.Unload;
            app.Unloaded = _ => ended.TrySetResult();
            app.Aborted = e => ended.TrySetException(e.Reason);
            if (id is { } saved)
            {
                app.Load(saved, WorkflowTestHost.Timeout);
                Assert.Equal(BookmarkResumptionResult.Success,
                    app.ResumeBookmark(WaitForSignal.BookmarkName, null, WorkflowTestHost.Timeout));
            }
            else app.Run(WorkflowTestHost.Timeout);
            await ended.Task.WaitAsync(WorkflowTestHost.Timeout);
            id = app.Id;
            extension.Dispose();
            await extension.DeliveryCompletion.WaitAsync(WorkflowTestHost.Timeout);
        }

        var requests = receiver.All("RequestData").Select(item => Received.Parse(item.GetRawText())).ToArray();
        Assert.Equal(["Unfinished", "Unfinished", "Closed"], requests.Select(Code));
        Assert.Equal([("1", "true"), ("2", "true"), ("3", null)], requests.Select(item => (item[Names.RunSegment], item[Names.RunSuspended])));
        Assert.Single(requests.Select(item => item.Operation).Distinct());
        Assert.Distinct(requests.Select(item => item.Id));
        Assert.Null(requests[0]["_MS.links"]);
        for (int part = 1; part < requests.Length; part++)
        {
            Assert.Contains(requests[part - 1].Id, requests[part]["_MS.links"]);
            Assert.Contains(requests[0].Operation!, requests[part]["_MS.links"]);
        }
        var events = receiver.All("EventData").Select(item => Received.Parse(item.GetRawText())).ToLookup(static item => item.Name);
        var paid = Assert.Single(events["Paid"]);
        Assert.Equal((requests[0].Operation, requests[2].Id, "3"), (paid.Operation, paid.Parent, paid[Names.RunSegment]));

        // The summary counts each part on its own. The request has the counts and leaves the document to the event.
        var summaries = events[TelemetrySchema.Prefix + "job.summary"].Select(item => JsonDocument.Parse(item["Record"]!).RootElement).ToArray();
        Assert.Equal([(1, true), (2, true), (3, false)],
            summaries.Select(item => (item.GetProperty("segment").GetInt32(), item.GetProperty("suspended").GetBoolean())));
        Assert.Equal(summaries.Select(item => item.GetProperty("activities").GetProperty("executed").GetRawText()),
            requests.Select(item => item[Names.RunActivitiesExecuted]));
        Assert.All(requests, item => Assert.Null(item[Names.RunSummary]));
    }

    [Fact]
    public void AFailedRunWithoutAnOutcomeIsNotUnfinished()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        var run = new RunContext(Guid.NewGuid(), new RunMetadata(), ValueRedaction.Default);
        var time = DateTime.UtcNow;
        sender.TrackSpan(SpanActivity.Convert(new SpanRecord(run, run.Trace.SpanId, null, "Main", time, time) { IsJob = true, Failed = true }, new(),
            CloudRole.Of(run), out _), CloudRole.Of(run));
        sender.Flush();
        var request = Received.Parse(receiver.Single("RequestData").GetRawText());
        Assert.Equal((false, "Faulted"), (request.Success, Code(request)));
    }

    private static string? Code(Received request) => request.Data.GetProperty("responseCode").GetString();

    // Its providers would discard events without an error and send requests without a role.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADisabledOpenTelemetrySdkTurnsTheWholeSinkOffWithOneWarning(bool initialized)
    {
        using var off = new SdkSwitch("True");
        var job = new TransactionJob();
        job.Settings[AppInsightsSettingKeys.LegacyEvents] = true;
        var step = new TrackEvent { EventName = "OrderPlaced" };
        Assert.Empty(await job.Run(initialized ? Workflow(step, Work("Save")) : step));
        Assert.Null(job.Error);
        Assert.Contains(AppInsightsActivityExtension.SdkDisabled, Assert.Single(job.Robot.Problems).Message);
        Assert.DoesNotContain(job.Robot.Log, entry => entry.Message.Contains("exported="));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("1")]
    public async Task OtherValuesOfTheSdkSwitchChangeNothing(string value)
    {
        using var on = new SdkSwitch(value);
        var job = new TransactionJob();
        var items = await job.Run(Workflow(new TrackEvent { EventName = "OrderPlaced" }));
        Assert.Equal(["EventData", "RemoteDependencyData", "RequestData"], items.Select(item => item.Kind).Distinct().Order());
        Assert.All(items, item => Assert.Equal(ProcessName, item.Role.Item1));
        Assert.Empty(job.Robot.Problems);
    }

    // A workflow can set the variable after Super Initialize. No item may leave or count as sent then, whether or
    // not the sender already has its exporters. An event that the SDK had accepted before still leaves.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ASwitchDuringTheJobFailsTheSend(bool exported, bool waiting)
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        var run = new RunContext(Guid.NewGuid(), new RunMetadata(), ValueRedaction.Default);
        var role = CloudRole.Of(run);
        var time = DateTime.UtcNow;
        System.Diagnostics.Activity Span(string name) =>
            SpanActivity.Convert(new SpanRecord(run, run.Trace.SpanId, null, name, time, time) { IsJob = true }, new(), role, out _);
        if (exported)
        {
            sender.TrackSpan(Span("First"), role);
            sender.Flush();
        }
        if (waiting)
        {
            sender.TrackEvent("Before", new Dictionary<string, string>(), null, new(role));
            sender.TrackSpan(Span("Waiting"), role);
        }
        using var off = new SdkSwitch("true");
        Assert.Throws<InvalidOperationException>(() => sender.TrackSpan(Span("After"), role));
        Assert.Throws<InvalidOperationException>(() => sender.TrackEvent("After", new Dictionary<string, string>(), null, new(role)));
        if (waiting) Assert.ThrowsAny<Exception>(sender.Flush);
        else sender.Flush();
        Assert.Equal((exported ? new[] { "First" } : []).Concat(waiting ? ["Before"] : []),
            Items(receiver).Where(item => item.Kind != "MetricData").Select(item => item.Name));
    }

    // Publishes one record at the end of each run, or of each of its activities.
    private sealed class Publisher(SinkEvent record, bool atEnd) : IWorkflowEventExtension
    {
        public string Name => nameof(Publisher);
        public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle;
        public bool AppliesTo(Activity activity) => !atEnd;
        public void OnActivityClosed(ExtensionExecutionContext context) => Publish();
        public void OnRunCompleted(RunCompletedEvent context) { if (atEnd) Publish(); }
        private void Publish() => Assert.True(RuntimeScope.Dispatcher!.TryPublishRecord(record, requireRecord: false));
    }

    // The callback comes after the request, when the run has no spans any more.
    [Theory]
    [InlineData("01")]
    [InlineData("00")]
    public void AnEventOfACompletionCallbackBelongsToTheJob(string flags)
    {
        const string trace = "4bf92f3577b34da6a3ce929d0e0e4736", caller = "00f067aa0ba902b7";
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        var run = CodedRun.Begin("Main.cs", trace: new($"00-{trace}-{caller}-{flags}", null),
            extensions: [extension, new Publisher(new("Summary"), atEnd: true)]);
        run.Step("Read the invoice", () => { });
        run.Complete();
        extension.Dispose();

        var items = Items(receiver);
        var summary = Assert.Single(items, item => item is { Kind: "EventData", Name: "Summary" });
        var request = items.SingleOrDefault(item => item.Kind == "RequestData");
        Assert.Equal(flags == "01", request != null);
        Assert.Equal((trace, request?.Id ?? caller), (summary.Operation, summary.Parent));
        Assert.Contains(summary.Parent!, run.TraceParent);
    }

    [Fact]
    public void ARecordThatTwoRunsPublishHasTheOriginOfEach()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        var publisher = new Publisher(new("Shared"), atEnd: false);
        CodedRun Begin(string process)
        {
            var robot = TestRobot.Create(".");
            ((TestRobot)robot).Publish(process);
            return CodedRun.Begin("Main.cs", robot, extensions: [extension, publisher]);
        }
        using CodedRun orders = Begin("Orders"), invoices = Begin("Invoices");
        // The end of the run publishes the record again. The first ones wait in the queue together.
        orders.Step("Send", () => { });
        invoices.Step("Send", () => { });
        invoices.Complete();
        orders.Complete();
        extension.Dispose();

        var items = Items(receiver);
        var shared = items.Where(item => item is { Kind: "EventData", Name: "Shared" }).ToArray();
        Assert.Equal(["Orders", "Invoices", "Invoices", "Orders"], shared.Select(item => item.Role.Item1));
        foreach (var item in shared)
        {
            var request = Assert.Single(items, other => other.Kind == "RequestData" && other.Role == item.Role);
            Assert.Equal((request.Operation, request.Id), (item.Operation, item.Parent));
        }
    }

    private sealed class SdkSwitch : IDisposable
    {
        private const string Name = "OTEL_SDK_DISABLED";
        internal SdkSwitch(string value) => Environment.SetEnvironmentVariable(Name, value);
        public void Dispose() => Environment.SetEnvironmentVariable(Name, null);
    }

    [Fact]
    public void ACodedRunIsARequestWithItsStepsAndEvents()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        var run = CodedRun.Begin("Main.cs", extensions: [extension], projectSettings: new Settings(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""",
        }));
        SuperCode.Step("Read the invoice", () => { });
        Assert.True(SuperCode.Track("InvoicePosted"));
        run.Complete();

        var items = Items(receiver).Where(item => item.Kind != "MetricData").ToArray();
        var request = Assert.Single(items, item => item.Kind == "RequestData");
        Assert.Single(items, item => item is { Kind: "RemoteDependencyData", Name: "Read the invoice" });
        Assert.Equal(request.Id, Assert.Single(items, item => item is { Kind: "EventData", Name: "InvoicePosted" }).Parent);
        Assert.All(items, item => Assert.Equal((request.Operation, request.Role), (item.Operation, item.Role)));
    }

    [Fact]
    public void EachItemOfASharedSinkKeepsTheRoleOfItsOwnRun()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        foreach (var process in new[] { "Orders", "Invoices", "Orders" })
        {
            var robot = TestRobot.Create(".");
            ((TestRobot)robot).Publish(process);
            var run = new RunContext(Guid.NewGuid(), new RunMetadata { Job = JobInformation.Read(robot) }, ValueRedaction.Default);
            sender.TrackEvent(process, new Dictionary<string, string>(), null, new(CloudRole.Of(run)));
            var time = DateTime.UtcNow;
            sender.TrackSpan(SpanActivity.Convert(new SpanRecord(run, run.Trace.SpanId, null, process, time, time) { IsJob = true }, new(), CloudRole.Of(run), out _), CloudRole.Of(run));
        }
        sender.Flush();
        var items = Items(receiver).Where(item => item.Kind != "MetricData").ToArray();
        Assert.Equal(6, items.Length);
        Assert.All(items, item => Assert.Equal((item.Name, Environment.MachineName, "1.2.3"), item.Role));
    }

    [Fact]
    public async Task TrackEventWithoutSuperInitializeStillNamesTheProcess()
    {
        var job = new TransactionJob();
        var item = Assert.Single(await job.Run(new TrackEvent { EventName = "OrderPlaced" }));
        Assert.Equal((ProcessName, Environment.MachineName, "1.2.3"), item.Role);
        Assert.Null(item.Operation);
        Assert.Empty(job.Robot.Problems);
    }

    [Fact]
    public async Task AWithheldMachineOrProcessNameIsNotReplacedByTheRealOne()
    {
        var job = new TransactionJob();
        job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] =
            $$"""{"id":"names","mode":"mask","patterns":["{{MachinePattern}}","Order entry"]}""";
        var items = await job.Run(Workflow(new TrackEvent { EventName = "OrderPlaced" }));
        Assert.NotEmpty(items);
        Assert.All(items, item =>
        {
            Assert.Equal(("[redacted]", "[redacted]"), (item.Role.Item1, item.Role.Item2));
            Assert.DoesNotContain(ProcessName, item.Raw);
        });
    }
}

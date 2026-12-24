using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Activity = System.Activities.Activity;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Trace context into and out of a job, observed as a collector and an HTTP service receive it.</summary>
public sealed class TraceContextTests
{
    private const string Trace = "0af7651916cd43dd8448eb211c80319c", Span = "b7ad6b7169203331";
    private const string Parent = $"00-{Trace}-{Span}-03", Unsampled = $"00-{Trace}-{Span}-02";
    private const string Other = "00-11111111111111111111111111111111-2222222222222222-01";

    private static ReceivedSpan JobOf(IEnumerable<ReceivedSpan> spans) => Assert.Single(spans, static span => span.Kind == 2);

    // Stands in for Set Capture Level, which lives in the Diagnostics package.
    private sealed class Quiet : NativeActivity, ICaptureLevelScope
    {
        public ActivityTelemetryLevel Level => ActivityTelemetryLevel.Off;
        public required Activity Body { get; init; }
        protected override void Execute(NativeActivityContext context) => context.ScheduleActivity(Body);
    }

    /// <summary>Keeps the outputs of Get Trace Context.</summary>
    private sealed class Holder
    {
        internal string? Parent, State;

        internal Activity Capture()
        {
            Variable<string> parent = new("parent"), state = new("state");
            return new Sequence
            {
                DisplayName = "Capture",
                Variables = { parent, state },
                Activities =
                {
                    new GetTraceContext { TraceParent = new(parent), TraceState = new(state) },
                    new Call { First = new(parent), Second = new(state), Seen = (a, b) => (Parent, State) = (a, b) },
                }
            };
        }
    }

    private sealed class Call : CodeActivity
    {
        public InArgument<Action>? Action { get; set; }
        public InArgument<string>? First { get; set; }
        public InArgument<string>? Second { get; set; }
        internal Action<string, string>? Seen { get; init; }

        protected override void Execute(CodeActivityContext context)
        {
            Action?.Get(context)?.Invoke();
            Seen?.Invoke(First!.Get(context), Second!.Get(context));
        }
    }

    private static Activity Do(string name, Action action) => new Call { DisplayName = name, Action = new(_ => action) };

    [Fact]
    public void AJobWithACallerInItsEnvironmentContinuesTheTrace()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var seen = new Holder();
        using (new Variables(("TRACEPARENT", Parent), ("TRACESTATE", "rojo=1, congo=2")))
            job.Run(Workflow(Work("Step"), seen.Capture()));

        var spans = receiver.Spans;
        var root = JobOf(spans);
        Assert.Equal(Span, root.ParentId);
        Assert.Equal("Order entry", root.Name);
        // The caller is in another process. The other parents are in this one.
        Assert.Equal(0x303u, root.Flags);
        Assert.All(spans, span => Assert.Equal((Trace, "rojo=1,congo=2"), (span.TraceId, span.TraceState)));
        Assert.All(spans.Except([root]), span => Assert.Equal(0x103u, span.Flags));
        Assert.Equal(root.Id, Assert.Single(spans, span => span.Name == "Main").ParentId);
        Assert.Equal(($"00-{Trace}-{root.Id}-03", "rojo=1,congo=2"), (seen.Parent, seen.State));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    [InlineData("false")]
    public void WithoutACallerTheTraceIdIsTheJobKeyUnlessTheSettingIsOff(string? setting)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        using (new Variables(("SUPER_EXTENSIONS_TRACE_ID_FROM_JOB_KEY", setting)))
        {
            job.Run(Workflow(Work("Step")));
            job.Run(Workflow(Work("Step")));
        }

        var traces = receiver.Spans.GroupBy(span => span.TraceId).ToArray();
        // Workflow instances of one job share its key, so they are separate job spans in one trace.
        Assert.Equal(2, receiver.Spans.Count(span => span is { Kind: 2, ParentId: null }));
        if (setting == "false")
        {
            Assert.Equal(2, traces.Length);
            Assert.DoesNotContain(traces, trace => trace.Key == job.Id.ToString("N"));
            Assert.All(receiver.Spans, span => Assert.Equal(0x103u, span.Flags));
        }
        else
        {
            Assert.Equal(job.Id.ToString("N"), Assert.Single(traces).Key);
            Assert.All(receiver.Spans, span => Assert.Equal(0x101u, span.Flags));
        }
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void AnUnreadableSettingKeepsTheJobKeyAndWarnsOnce()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings["Super.Extensions.TraceIdFromJobKey"] = "perhaps";
        job.Run(Workflow(Work("Step")));
        Assert.All(receiver.Spans, span => Assert.Equal(job.Id.ToString("N"), span.TraceId));
        Assert.Contains("SUPER-D022", Assert.Single(job.Warnings));
    }

    [Theory]
    [InlineData("input")]
    [InlineData("argument")]
    [InlineData("environment")]
    public void TheMostExplicitCallerWins(string source)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // A less explicit source has another context, even a malformed one.
        string Lower(bool active) => active ? Parent : Other;
        var initialize = Initialize();
        if (source == "input") (initialize.TraceParent, initialize.TraceState) = (Parent, "a=1");
        var workflow = new DynamicActivity
        {
            Properties =
            {
                // Studio keeps the case of the name that a developer enters.
                new() { Name = "in_traceParent", Type = typeof(InArgument<string>) },
                new() { Name = "in_TraceState", Type = typeof(InArgument<string>) },
            },
            Implementation = () => new Sequence { DisplayName = "Main", Activities = { initialize, Work("Step") } },
        };
        var inputs = new Dictionary<string, object>();
        if (source != "environment")
            (inputs["in_traceParent"], inputs["in_TraceState"]) = (Lower(source == "argument"), source == "argument" ? "a=1" : "b=2");
        using (new Variables(("TRACEPARENT", Lower(source == "environment")), ("TRACESTATE", source == "environment" ? "a=1" : "c=3")))
        {
            var invoker = new WorkflowInvoker(workflow);
            invoker.Extensions.Add(job.Executor);
            invoker.Invoke(inputs, Limit);
        }

        Assert.All(receiver.Spans, span => Assert.Equal((Trace, "a=1"), (span.TraceId, span.TraceState)));
        Assert.Equal(Span, JobOf(receiver.Spans).ParentId);
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void EveryRunReadsItsOwnEnvironment()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var workflow = Workflow(Work("Step"));
        using (new Variables(("TRACEPARENT", Parent))) job.Run(workflow);
        using (new Variables(("TRACEPARENT", Other))) job.Run(workflow);
        job.Run(workflow);
        Assert.Equal([Trace, "11111111111111111111111111111111", job.Id.ToString("N")],
            receiver.Spans.Where(span => span.Kind == 2).Select(span => span.TraceId));
    }

    [Theory]
    [InlineData("00-SECRET", null)]
    [InlineData("00-0AF7651916CD43DD8448EB211C80319C-b7ad6b7169203331-01", null)]
    [InlineData("00-00000000000000000000000000000000-b7ad6b7169203331-01", "a=1")]
    public void AMalformedCallerIsIgnoredWithOneWarning(string parent, string? state)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var initialize = Initialize();
        initialize.TraceParent = "SECRET";
        using (new Variables(("TRACEPARENT", parent), ("TRACESTATE", state)))
            job.Run(new Sequence { DisplayName = "Main", Activities = { initialize, Work("Step") } });

        Assert.Null(JobOf(receiver.Spans).ParentId);
        Assert.All(receiver.Spans, span => Assert.Equal((job.Id.ToString("N"), null), (span.TraceId, span.TraceState)));
        var warning = Assert.Single(job.Warnings);
        Assert.Contains("SUPER-D022", warning);
        Assert.Contains("the inputs of Super Initialize and the environment", warning);
        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains("SECRET") || message.Contains(Span) || message.Contains(parent));
    }

    [Fact]
    public void AMalformedTraceStateKeepsTheParent()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        using (new Variables(("TRACEPARENT", Parent), ("TRACESTATE", "SECRET"))) job.Run(Workflow(Work("Step")));
        Assert.All(receiver.Spans, span => Assert.Equal((Trace, null), (span.TraceId, span.TraceState)));
        Assert.Contains("SUPER-D022", Assert.Single(job.Warnings));
        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains("SECRET"));
    }

    [Fact]
    public void AJobOfAnUnsampledTraceSendsNoSpansButPassesItOn()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var seen = new Holder();
        using (new Variables(("TRACEPARENT", Unsampled), ("TRACESTATE", "a=1"))) job.Run(Workflow(Work("Step"), seen.Capture()));
        Assert.Empty(receiver.Requests);
        Assert.Equal((Unsampled, "a=1"), (seen.Parent, seen.State));
        Assert.Empty(job.Warnings);
        Assert.Single(job.Robot.Entries, entry => entry.Level == TraceEventType.Information && entry.Message.Contains("does not record this trace"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutAnExporterTheContextStillReachesTheNextSystem(bool caller)
    {
        using var job = new TestJob();
        job.Settings[Keys.Enabled] = false;
        var seen = new Holder();
        using (new Variables(("TRACEPARENT", caller ? Parent : null), ("TRACESTATE", caller ? "a=1" : null)))
            job.Run(Workflow(seen.Capture()));
        // This job has no span that a backend could show, so the caller's span stays the parent.
        if (caller) Assert.Equal((Parent, "a=1"), (seen.Parent, seen.State));
        else
        {
            Assert.Matches($"^00-{job.Id:N}-[0-9a-f]{{16}}-01$", seen.Parent);
            Assert.Equal("", seen.State);
        }
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACallerThatArrivesAfterTheFirstSpanBecomesALink(bool spanSent)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var root = new Sequence { DisplayName = "Main", Activities = { Initialize(), Work("Late") } };
        if (spanSent) root.Activities.Insert(0, Work("Early"));
        RunWithEarlyTracking(root, receiver, job, new() { [SuperExtensionsSettingKeys.VolumePolicy] = Everything });

        var trace = Assert.Single(receiver.Spans.Select(span => span.TraceId).Distinct());
        var span = JobOf(receiver.Spans);
        if (!spanSent)
        {
            Assert.Equal((Trace, Span), (trace, span.ParentId));
            Assert.Empty(span.Links);
            return;
        }
        Assert.NotEqual(Trace, trace);
        Assert.NotEqual(job.Id.ToString("N"), trace);
        Assert.Null(span.ParentId);
        Assert.Null(span.TraceState);
        var link = Assert.Single(span.Links);
        Assert.Equal((Trace, Span, "a=1", 0x303u), (link.TraceId, link.SpanId, link.TraceState, link.Flags));
    }

    [Fact]
    public void ALateCallerKeepsItsLinkOnAFullJobSpan()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var root = new Sequence { DisplayName = "Main", Activities = { Work("Early"), Initialize() } };
        for (int i = 0; i < SpanTree.MaxLinks; i++)
            root.Activities.Add(new LinkTraceFromItem { SpecificContent = new(_ => Message("", null, Other, null)) });
        // Without a visible container the job span gets the links. The rules of the job apply after Super Initialize.
        const string rules = """[{"displayName":"Main","level":"Off"}]""";
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = rules;
        RunWithEarlyTracking(root, receiver, job, new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = Everything,
            [SuperExtensionsSettingKeys.ActivityRules] = rules,
        });

        var links = JobOf(receiver.Spans).Links;
        Assert.Equal(SpanTree.MaxLinks, links.Length);
        Assert.Equal((Trace, Span), (links[0].TraceId, links[0].SpanId));
        Assert.Single(links, link => link.TraceId == Trace);
        Assert.Contains("SUPER-D022", Assert.Single(job.Warnings));
    }

    // The host reports activities before Super Initialize reads the caller from the environment.
    private static void RunWithEarlyTracking(Activity root, Receiver receiver, TestJob job, Dictionary<string, object> settings)
    {
        using var supplied = new OpenTelemetryExtension(new ProjectSettings(new() { [Keys.Endpoint] = receiver.Address }));
        using var caller = new Variables(("TRACEPARENT", Parent), ("TRACESTATE", "a=1"));
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [supplied], projectSettings: new ProjectSettings(settings));
        invoker.Extensions.Add(job.Executor);
        invoker.Invoke(Limit);
    }

    private static Activity Inject(IDictionary? target, List<bool>? results = null, TraceContextKeys keys = default, bool overwrite = false)
    {
        var injected = new Variable<bool>("injected");
        return new Sequence
        {
            DisplayName = "Prepare",
            Variables = { injected },
            Activities =
            {
                new InjectTraceContext { Target = new(_ => target!), Keys = keys, Overwrite = overwrite, Injected = new(injected) },
                new AddToCollection<bool> { Collection = new(_ => results ?? new List<bool>()), Item = new(injected) },
            }
        };
    }

    [Fact]
    public void AnHttpServiceReceivesTheInjectedHeaders()
    {
        using var receiver = new Receiver();
        using var service = new Receiver();
        using var job = new TestJob(receiver.Address);
        var headers = new Dictionary<string, string> { ["Accept"] = "text/plain" };
        using (new Variables(("TRACEPARENT", Parent), ("TRACESTATE", "rojo=1,congo=2")))
            job.Run(Workflow(Inject(headers), Do("Call the service", () =>
            {
                using var client = new HttpClient();
                using var request = new HttpRequestMessage(HttpMethod.Get, service.Address + "/orders");
                foreach (var (name, value) in headers) Assert.True(request.Headers.TryAddWithoutValidation(name, value));
                using var response = client.Send(request);
                response.EnsureSuccessStatusCode();
            })));

        var received = Assert.Single(service.Requests).Headers;
        Assert.True(System.Diagnostics.ActivityContext.TryParse(received["traceparent"], received["tracestate"], isRemote: true, out var context));
        var span = JobOf(receiver.Spans);
        Assert.Equal((Trace, span.Id), (context.TraceId.ToHexString(), context.SpanId.ToHexString()));
        Assert.True(context.TraceFlags.HasFlag(ActivityTraceFlags.Recorded));
        Assert.Equal("rojo=1,congo=2", context.TraceState);
        Assert.Equal("text/plain", received["Accept"]);
    }

    [Fact]
    public void InjectFillsEveryKindOfDictionaryAndKeepsAnExistingContext()
    {
        using var job = new TestJob();
        job.Settings[Keys.Enabled] = false;
        var item = new Dictionary<string, object> { ["Id"] = 7 };
        var arguments = new Dictionary<string, object>();
        var existing = new Dictionary<string, string> { ["Traceparent"] = Other, ["tracestate"] = "old=1" };
        var onlyState = new Dictionary<string, string> { ["TraceState"] = "old=1" };
        var replaced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["TraceParent"] = Other, ["TRACESTATE"] = "old=1" };
        var exact = new Dictionary<string, object> { ["traceparent"] = Other, ["tracestate"] = "old=1" };
        var results = new List<bool>();
        using (new Variables(("TRACEPARENT", Parent)))
            job.Run(Workflow(Inject(item, results), Inject(arguments, results, TraceContextKeys.JobArguments), Inject(existing, results),
                Inject(onlyState, results), Inject(replaced, results, overwrite: true), Inject(exact, results, overwrite: true)));

        Assert.Equal([true, true, false, false, true, true], results);
        Assert.Equal(new Dictionary<string, object> { ["Id"] = 7, ["traceparent"] = Parent }, item);
        // The new context has no trace state, so the old one must not stay next to it.
        Assert.Equal(new Dictionary<string, object> { ["in_TraceParent"] = Parent }, arguments);
        Assert.Equal((2, Other, "old=1"), (existing.Count, existing["Traceparent"], existing["tracestate"]));
        Assert.Equal("old=1", Assert.Single(onlyState).Value);
        Assert.Equal(new KeyValuePair<string, string>("traceparent", Parent), Assert.Single(replaced));
        Assert.Equal(new KeyValuePair<string, object>("traceparent", Parent), Assert.Single(exact));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("acme=[x")]
    [InlineData("rojo=1,acme=\"x\"")]
    public void ATraceStateThatAQueueCanRefuseStaysOutOfTheItem(string state)
    {
        using var job = new TestJob();
        job.Settings[Keys.Enabled] = false;
        var item = new Dictionary<string, object> { ["Id"] = 7 };
        var old = new Dictionary<string, object> { ["traceparent"] = Other, ["tracestate"] = "old=1" };
        var headers = new Dictionary<string, string>();
        var arguments = new Dictionary<string, object>();
        var results = new List<bool>();
        using (new Variables(("TRACEPARENT", Parent), ("TRACESTATE", state)))
            job.Run(Workflow(Inject(item, results), Inject(old, results, overwrite: true), Inject(headers, results),
                Inject(arguments, results, TraceContextKeys.JobArguments)));

        Assert.Equal([true, true, true, true], results);
        Assert.Equal(new Dictionary<string, object> { ["Id"] = 7, ["traceparent"] = Parent }, item);
        Assert.Equal(new KeyValuePair<string, object>("traceparent", Parent), Assert.Single(old));
        // Both characters are valid in a header and in an argument.
        Assert.Equal(state, headers["tracestate"]);
        Assert.Equal(state, arguments["in_TraceState"]);
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("read-only")]
    [InlineData("numbers")]
    [InlineData("numeric keys")]
    public void AnUnsuitableDictionaryStaysUnchangedAndTheJobContinues(string kind)
    {
        IDictionary? target = kind switch
        {
            "read-only" => new ReadOnlyDictionary<string, string>(new Dictionary<string, string>()),
            "numbers" => new Dictionary<string, int>(),
            "numeric keys" => new Dictionary<int, string>(),
            _ => null,
        };
        using var job = new TestJob();
        job.Settings[Keys.Enabled] = false;
        var results = new List<bool>();
        job.Run(Workflow(Inject(target, results)));
        Assert.False(Assert.Single(results));
        Assert.Equal(0, target?.Count ?? 0);
        Assert.Contains("SUPER-D022", Assert.Single(job.Warnings));
    }

    // Its values can change. Its keys cannot.
    private sealed class FixedKeys : Hashtable
    {
        public override bool IsFixedSize => true;
        public override void Remove(object key) => throw new NotSupportedException();
    }

    [Fact]
    public void ADictionaryThatCannotLoseAKeyKeepsTheOldContext()
    {
        using var job = new TestJob();
        job.Settings[Keys.Enabled] = false;
        var target = new FixedKeys { ["traceparent"] = Other, ["tracestate"] = "old=1" };
        var results = new List<bool>();
        job.Run(Workflow(Inject(target, results, overwrite: true)));
        Assert.False(Assert.Single(results));
        Assert.Equal((Other, "old=1"), (target["traceparent"], target["tracestate"]));
        Assert.Contains("SUPER-D022", Assert.Single(job.Warnings));
    }

    [Fact]
    public void ADisabledRunHasNoContextAndNoWarning()
    {
        using var job = new TestJob();
        var headers = new Dictionary<string, string>();
        var results = new List<bool>();
        var seen = new Holder();
        using (new Variables(("SUPER_DISABLED", "true"), ("TRACEPARENT", Parent)))
            job.Run(Workflow(Inject(headers, results), seen.Capture(), Item(new() { ["traceparent"] = Other }, results, Work("Step"))));
        Assert.Empty(headers);
        Assert.Equal([false, false], results);
        Assert.Equal(("", ""), (seen.Parent, seen.State));
        Assert.Empty(job.Warnings);
    }

    /// <summary>A container for one queue item, with Link Trace From Item as its first step.</summary>
    private static Sequence Item(Dictionary<string, object>? content, List<bool>? results, params Activity[] steps)
    {
        var linked = new Variable<bool>("linked");
        var body = new Sequence
        {
            DisplayName = "Process item",
            Variables = { linked },
            Activities =
            {
                new LinkTraceFromItem
                {
                    DisplayName = "Link", SpecificContent = new(_ => content!), Linked = new(linked),
                    QueueName = new(_ => Value(content, "queue")), ItemId = new(_ => Value(content, "id")),
                },
                new AddToCollection<bool> { DisplayName = "Note", Collection = new(_ => results ?? new List<bool>()), Item = new(linked) },
            }
        };
        foreach (var step in steps) body.Activities.Add(step);
        return body;
    }

    private static string Value(Dictionary<string, object>? content, string name) => (string)content?.GetValueOrDefault(name)!;

    private static Dictionary<string, object> Message(string id, string? queue = "Orders", string parent = Parent, string? state = null)
    {
        var item = new Dictionary<string, object> { ["traceparent"] = parent, ["id"] = id };
        if (queue != null) item["queue"] = queue;
        if (state != null) item["tracestate"] = state;
        return item;
    }

    [Fact]
    public void AnItemWithAContextTurnsItsContainerIntoALinkedConsumerSpan()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // The default selection leaves out nested sequences. The link is an explicit request for this one.
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        var results = new List<bool>();
        job.Run(Workflow(Item(Message("item-1", state: "a=1"), results, Work("Post")), new Sequence { DisplayName = "Clean up", Activities = { Work("Close") } }));

        Assert.Equal([true], results);
        var spans = receiver.Spans;
        var consumer = Assert.Single(spans, span => span.Kind == 5);
        Assert.Equal("process Orders", consumer.Name);
        Assert.Equal(0, consumer.Status);
        // A link and not a parent. The item keeps the trace of the job that processes it.
        Assert.All(spans, span => Assert.Equal(job.Id.ToString("N"), span.TraceId));
        Assert.Equal(Assert.Single(spans, span => span.Name == "Main").Id, consumer.ParentId);
        var link = Assert.Single(consumer.Links);
        Assert.Equal((Trace, Span, "a=1", 0x303u), (link.TraceId, link.SpanId, link.TraceState, link.Flags));
        Assert.Empty(link.Attributes);
        Assert.Equal(("uipath_orchestrator", "process", "process", "Orders", "item-1"),
            (consumer.Attributes[Names.MessagingSystemName], consumer.Attributes[Names.MessagingOperationName],
                consumer.Attributes[Names.MessagingOperationType], consumer.Attributes[Names.MessagingDestinationName],
                consumer.Attributes[Names.MessagingMessageId]));
        Assert.Equal("Sequence", consumer.Attributes[Names.ActivityType]);
        Assert.All(["Link", "Post"], name => Assert.Equal(consumer.Id, Assert.Single(spans, span => span.Name == name).ParentId));
        Assert.DoesNotContain(spans, span => span.Name == "Clean up");
        Assert.All(spans.Except([consumer]), span => Assert.Empty(span.Links));
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void AnItemWithoutAUsableContextChangesNothing()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var results = new List<bool>();
        job.Run(Workflow(
            Item(new() { ["Id"] = 1 }, results), Item(new() { ["traceparent"] = null! }, results), Item(null, results),
            Item(Message("1", parent: "SECRET"), results)));
        Assert.Equal([false, false, false, false], results);
        Assert.DoesNotContain(receiver.Spans, span => span.Kind == 5 || span.Links.Length > 0);
        // An item from a dispatcher without tracing is normal. Only the malformed one needs attention.
        Assert.Contains("in a queue item", Assert.Single(job.Warnings));
        Assert.DoesNotContain(job.Robot.Messages, message => message.Contains("SECRET"));
    }

    [Theory]
    [InlineData("outside", true, true)]
    [InlineData("outside", true, false)]
    [InlineData("inside", false, true)]
    [InlineData("inside", false, false)]
    [InlineData("nowhere", true, true)]
    [InlineData("nowhere", true, false)]
    [InlineData("rethrown", true, true)]
    [InlineData("rethrown", true, false)]
    public void AConsumerSpanFailsIfAFaultLeavesTheContainer(string handler, bool failed, bool selected)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var workflow = FailingItem(handler);
        // The link needs no selection of its own under Additional events.
        if (!selected) workflow.Activities[0] = new SuperInitialize();
        var error = Record.Exception(() => job.Run(workflow));

        Assert.Equal(handler == "nowhere", error is FormatException);
        var consumer = Assert.Single(receiver.Spans, span => span.Kind == 5);
        Assert.Equal(failed ? 2 : 0, consumer.Status);
        Assert.Equal(failed ? "System.FormatException" : null, consumer.Attributes.GetValueOrDefault(Names.ErrorType));
        Assert.Equal(handler == "nowhere" ? 2 : 0, JobOf(receiver.Spans).Status);
        Assert.Empty(job.Warnings);
    }

    private static Sequence FailingItem(string handler)
    {
        var fail = new Fail(new FormatException("Bad item")) { DisplayName = "Fail" };
        Activity Handle(Activity step, bool rethrow = false) => new TryCatch
        {
            DisplayName = "Try", Try = step,
            Catches = { new Catch<FormatException> { Action = new() { Handler = rethrow ? new Rethrow() : Work("Handled") } } },
        };
        Activity body = Item(Message("1"), null, handler == "inside" ? Handle(fail) : handler == "rethrown" ? Handle(fail, rethrow: true) : fail);
        return Workflow(handler is "outside" or "rethrown" ? Handle(body) : body, Work("Next"));
    }

    [Theory]
    [InlineData("outside", "Fail", SpanTree.OtherError)]
    [InlineData("inside", "Fail", null)]
    [InlineData("nowhere", "Fail", SpanTree.OtherError)]
    [InlineData("rethrown", "Fail", SpanTree.OtherError)]
    [InlineData("rethrown", "Rethrow", "System.FormatException")]
    public void AHiddenStepStillFailsTheConsumerAroundIt(string handler, string hidden, string? error)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = $$"""[{"displayName":"{{hidden}}","level":"Off"}]""";
        Record.Exception(() => job.Run(FailingItem(handler)));

        Assert.DoesNotContain(receiver.Spans, span => span.Name == hidden);
        var consumer = Assert.Single(receiver.Spans, span => span.Kind == 5);
        Assert.Equal(error == null ? 0 : 2, consumer.Status);
        Assert.Equal(error, consumer.Attributes.GetValueOrDefault(Names.ErrorType));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ItemsInParallelHaveTheirOwnLinksAndStatus(bool selected)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var value = new DelegateInArgument<string>("item");
        // Both containers are open before either of them links its item.
        var item = new Sequence
        {
            DisplayName = "Process item",
            Activities =
            {
                new Delay { DisplayName = "Wait", Duration = TimeSpan.FromMilliseconds(50) },
                new LinkTraceFromItem
                {
                    SpecificContent = new(context => Message("", null, value.Get(context) == "bad" ? Other : Parent, null)),
                    QueueName = "Orders", ItemId = new(value),
                },
                new If(context => value.Get(context) == "bad") { Then = new Fail(new FormatException("Bad item")) },
            }
        };
        var workflow = Workflow(new ParallelForEach<string>
        {
            Values = new(_ => new[] { "good", "bad" }),
            Body = new()
            {
                Argument = value,
                Handler = new TryCatch { Try = item, Catches = { new Catch<FormatException> { Action = new() { Handler = Work("Handled") } } } },
            }
        });
        if (!selected) workflow.Activities[0] = new SuperInitialize();
        job.Run(workflow);

        Assert.Equal([("bad", "11111111111111111111111111111111", 2u), ("good", Trace, 0u)],
            receiver.Spans.Where(span => span.Kind == 5).Select(span =>
                ((string)span.Attributes[Names.MessagingMessageId], Assert.Single(span.Links).TraceId, (uint)span.Status)).Order());
        Assert.DoesNotContain(receiver.Spans, span => span.Name == "Process item");
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void AContainerWithSeveralItemsHasALinkForEach()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var both = Item(Message("item-1"), null);
        both.Activities.Add(new LinkTraceFromItem
        {
            SpecificContent = new(_ => Message("", null, Other, null)), QueueName = "Orders", ItemId = "item-2",
        });
        var many = new Sequence { DisplayName = "Many" };
        for (int i = 0; i < SpanTree.MaxLinks + 2; i++)
            many.Activities.Add(new LinkTraceFromItem { SpecificContent = new(_ => Message("", null, Other, null)) });
        job.Run(Workflow(both, many));

        var consumer = Assert.Single(receiver.Spans, span => span.Name == "process Orders");
        Assert.Equal([(Trace, "item-1"), ("11111111111111111111111111111111", "item-2")],
            consumer.Links.Select(link => (link.TraceId, (string)link.Attributes[Names.MessagingMessageId])));
        Assert.DoesNotContain(Names.MessagingMessageId, consumer.Attributes.Keys);
        Assert.Equal(SpanTree.MaxLinks, Assert.Single(receiver.Spans, span => span.Name == "process").Links.Length);
        Assert.Contains("SUPER-D022", Assert.Single(job.Warnings));
    }

    [Theory]
    [InlineData("Process item")]
    [InlineData("*")]
    public void AHiddenContainerPassesTheLinkOutwards(string hidden)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = $$"""[{"displayName":"{{hidden}}","level":"Off"}]""";
        job.Run(Workflow(Item(Message("item-1", "Orders"), null, Work("Post"))));

        var owner = Assert.Single(receiver.Spans, span => span.Links.Length > 0);
        Assert.Equal(hidden == "*" ? 2 : 5, owner.Kind);
        if (hidden == "*") Assert.Equal("item-1", Assert.Single(owner.Links).Attributes[Names.MessagingMessageId]);
        // Main is the next visible activity.
        else Assert.Equal((JobOf(receiver.Spans).Id, "process Orders"), (owner.ParentId, owner.Name));
        Assert.DoesNotContain(receiver.Spans, span => span.Name == "Process item");
    }

    [Fact]
    public void AScopeThatHidesTheContainerPassesTheLinkOutwards()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(new Quiet { DisplayName = "Quiet", Body = Item(Message("item-1", "Orders"), null, Work("Post")) }));

        // The scope itself stays visible. It has the level of the activities around it.
        var owner = Assert.Single(receiver.Spans, span => span.Links.Length > 0);
        Assert.Equal((Assert.Single(receiver.Spans, span => span.Name == "Main").Id, "process Orders"), (owner.ParentId, owner.Name));
        Assert.DoesNotContain(receiver.Spans, span => span.ParentId == owner.Id);
    }

    [Fact]
    public void QueueNamesAndItemIdsPassTheRedactionPolicy()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(Item(Message("jane.doe@example.org", "Orders jane.doe@example.org"), null)));
        var consumer = Assert.Single(receiver.Spans, span => span.Kind == 5);
        Assert.StartsWith("process Orders ", consumer.Name);
        Assert.DoesNotContain("example.org", consumer.Name + consumer.Attributes[Names.MessagingDestinationName] + consumer.Attributes[Names.MessagingMessageId]);
    }

    [Fact]
    public void TheSampleConnectsTheDispatcherAndThePerformer()
    {
        using var receiver = new Receiver();
        static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "TraceContext", file);
        void AssertTree(ReceivedSpan[] spans, string process, int tree)
        {
            var names = spans.ToDictionary(span => span.Id, span => span.Kind == 2 ? process : span.Name);
            Assert.Equal(SampleTests.Tree(Sample("README.md"), tree).Order(), spans.Select(span =>
                (span.ParentId == null ? "" : names[span.ParentId], names[span.Id], span.Status == 2)).Order());
        }

        IDictionary<string, object> Job(string file, IDictionary<string, object> inputs)
        {
            using var job = new TestJob(receiver.Address);
            job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
            var workflow = ActivityXamlServices.Load(Sample(file),
                new ActivityXamlServicesSettings { CompileExpressions = true });
            workflow.DisplayName = Path.GetFileNameWithoutExtension(file);
            var invoker = new WorkflowInvoker(workflow);
            invoker.Extensions.Add(job.Executor);
            var outputs = invoker.Invoke(inputs, Limit);
            Assert.Empty(job.Warnings);
            return outputs;
        }

        var item = (Dictionary<string, object>)Job("Dispatch.xaml", new Dictionary<string, object>())["SpecificContent"];
        // Orchestrator stores the item as JSON between the two jobs.
        var stored = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(System.Text.Json.JsonSerializer.Serialize(item))!;
        Assert.Equal(["InvoiceNumber", "traceparent"], stored.Keys.Order());
        var dispatcher = JobOf(receiver.Spans);
        AssertTree(receiver.Spans, "Dispatcher", tree: 1);
        Job("Perform.xaml", new Dictionary<string, object> { ["SpecificContent"] = stored.ToDictionary(pair => pair.Key, pair => (object)pair.Value) });

        var performer = receiver.Spans.Where(span => span.TraceId != dispatcher.TraceId).ToArray();
        AssertTree(performer, "Performer", tree: 2);
        var consumer = Assert.Single(performer, span => span.Name == "process Invoices");
        var link = Assert.Single(consumer.Links);
        Assert.Equal((dispatcher.TraceId, dispatcher.Id), (link.TraceId, link.SpanId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSampleFollowsTheJobIntoAnIsolatedWorkflow(bool pass)
    {
        static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "ChildWorkflow", file);
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        IDictionary<string, object> Execute(string file, Dictionary<string, object> inputs)
        {
            var workflow = ActivityXamlServices.Load(Sample(file), new ActivityXamlServicesSettings { CompileExpressions = file == "Main.xaml" });
            workflow.DisplayName = Path.GetFileNameWithoutExtension(file);
            var invoker = new WorkflowInvoker(workflow);
            invoker.Extensions.Add(job.Executor);
            return invoker.Invoke(inputs, Limit);
        }

        var outputs = Execute("Main.xaml", []);
        int before = receiver.Spans.Length;
        // An isolated workflow receives its arguments as JSON.
        var arguments = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, object> { ["in_TraceParent"] = outputs["TraceParent"] }))!;
        Execute("Child.xaml", pass ? arguments.ToDictionary(pair => pair.Key, pair => (object)pair.Value) : []);

        var spans = receiver.Spans;
        Assert.Empty(job.Warnings);
        if (!pass)
        {
            Assert.Equal(before, spans.Length);
            return;
        }
        var names = spans.ToDictionary(span => span.Id,
            span => span.Kind != 2 ? span.Name : span.ParentId == null ? "Invoices" : "Invoices, isolated");
        Assert.Equal(SampleTests.Tree(Sample("README.md"), 1).Order(), spans.Select(span =>
            (span.ParentId == null ? "" : names[span.ParentId], names[span.Id], span.Status == 2)).Order());
        Assert.Single(spans.Select(span => span.TraceId).Distinct());
    }
}

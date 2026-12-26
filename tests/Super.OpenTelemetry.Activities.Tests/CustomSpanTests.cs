using System.Activities;
using System.Activities.Statements;
using System.Text;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;
using Names = Super.Extensions.TelemetryConventions;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Spans, attributes, events and exceptions that a workflow adds, as a collector receives them.</summary>
public sealed class CustomSpanTests
{
    private const string BadInput = "System.InvalidOperationException";
    private const string Found = "Configuration details withheld.", Unsure = "[redacted]";
    private static readonly string[] Added = ["Add Span Attributes", "Add Span Event", "Record Exception"];

    private static StartSpan Span(string name, params Activity[] steps)
    {
        var span = new StartSpan { DisplayName = "Scope of " + name, Name = name };
        foreach (var step in steps) span.Activities.Add(step);
        return span;
    }

    private static Dictionary<string, InArgument> Rows(params (string Name, object? Value)[] rows) =>
        rows.ToDictionary(static row => row.Name, static row => Input(row.Value));

    private static InArgument Input(object? value) => value switch
    {
        int number => (InArgument)new InArgument<int>(number),
        string text => new InArgument<string>(text),
        _ => new InArgument<object>((ActivityContext _) => value!),
    };

    private static AddSpanAttributes Set(string name, object? value, SpanTarget target = SpanTarget.Current) =>
        new() { Attributes = Rows((name, value)), Target = target };

    private static TryCatch Catch<T>(Activity step, Func<DelegateInArgument<T>, Activity> handler, string name = "Recover") where T : Exception
    {
        var error = new DelegateInArgument<T>("error");
        return new() { DisplayName = name, Try = step, Catches = { new Catch<T> { Action = new() { Argument = error, Handler = handler(error) } } } };
    }

    private static RecordException Keep(DelegateInArgument<Exception> error, bool failed = false) =>
        new() { Exception = new InArgument<Exception>(error), SetErrorStatus = failed };

    private static ReceivedSpan One(Receiver receiver, string name) => Assert.Single(receiver.Spans, span => span.Name == name);
    private static ReceivedSpan Job(Receiver receiver) => Assert.Single(receiver.Spans, span => span.Kind == 2);
    private static string Parent(Receiver receiver, string name) =>
        One(receiver, name).ParentId is { } id ? receiver.Spans.Single(span => span.Id == id).Name : "";

    [Fact]
    public void ActivitiesInsideAStartSpanAreItsChildrenAndTheStepsHaveNoSpans()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var outer = Span("Process invoice", Work("Read"), Span("Look up", Work("Call")), Set("invoice.id", "INV-1"),
            new AddSpanEvent { EventName = "Saved" }, Work("Save"));
        outer.Attributes = Rows(("invoice.lines", 3));
        ((StartSpan)outer.Activities[1]).Kind = SpanKind.Client;
        job.Run(Workflow(Work("Before"), outer, Work("After")));

        Assert.Empty(job.Warnings);
        Assert.Equal(["After", "Before", "Call", "Look up", "Main", "Order entry", "Process invoice", "Read", "Save", "Super Initialize"],
            receiver.Spans.Select(span => span.Name).Order());
        Assert.Equal(["Process invoice", "Process invoice", "Process invoice", "Look up", "Main", "Main"],
            new[] { "Read", "Save", "Look up", "Call", "Process invoice", "After" }.Select(name => Parent(receiver, name)));
        var span = One(receiver, "Process invoice");
        Assert.Equal((1, 3, 0), (span.Kind, One(receiver, "Look up").Kind, span.Status));
        Assert.Equal((3L, "INV-1"), (span.Attributes["invoice.lines"], span.Attributes["invoice.id"]));
        Assert.Equal("StartSpan", span.Attributes[Names.ActivityType]);
        var saved = Assert.Single(span.Events);
        Assert.Equal("Saved", saved.Get<string>("name"));
        Assert.InRange(saved.Get<ulong>("time_unix_nano"), span.Start, span.End);
    }

    [Theory]
    [InlineData(SpanKind.Internal, 1)]
    [InlineData(SpanKind.Server, 2)]
    [InlineData(SpanKind.Client, 3)]
    [InlineData(SpanKind.Producer, 4)]
    [InlineData(SpanKind.Consumer, 5)]
    public void EachKindHasTheNumberOfTheProtocol(SpanKind kind, int expected)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var span = Span("Work");
        span.Kind = kind;
        job.Run(Workflow(span));
        Assert.Equal(expected, One(receiver, "Work").Kind);
    }

    [Fact]
    public void AnUnhandledFaultGivesTheSpanTheStatusErrorAndReachesTheHostUnchanged()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var error = new InvalidOperationException("Bad input");
        var thrown = Assert.Throws<InvalidOperationException>(() => job.Run(Workflow(Span("Process", new Fail(error), Work("Unreached")))));

        Assert.Same(error, thrown);
        var span = One(receiver, "Process");
        Assert.Equal((2, BadInput, "Faulted"), (span.Status, span.Attributes[Names.ErrorType], span.Attributes[Names.ActivityState]));
        Assert.Equal(2, Job(receiver).Status);
        Assert.DoesNotContain(receiver.Spans, item => item.Name == "Unreached");
    }

    [Theory]
    [InlineData(ActivityTelemetryLevel.Inherit, BadInput)]
    // The fault still counts if a capture level hides the activity that raised it, but not the exception.
    [InlineData(ActivityTelemetryLevel.Off, SpanTree.OtherError)]
    public void AFaultThatAnOuterHandlerTakesStillFailsTheSpanThatItLeft(ActivityTelemetryLevel level, string type)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var error = new InvalidOperationException("Bad input");
        Exception? caught = null;
        var step = new SetCaptureLevel { Level = level, Body = new() { Handler = new Fail(error) } };
        job.Run(Workflow(Span("Whole", Catch<Exception>(Span("Attempt", Span("Inner", step)), problem => new Note(problem, seen => caught = seen)), Work("After"))));

        Assert.Same(error, caught);
        // The runtime reports Canceled for both, because the handler stopped them.
        foreach (var name in new[] { "Attempt", "Inner" })
            Assert.Equal((2, type, "Canceled"), (One(receiver, name).Status, One(receiver, name).Attributes[Names.ErrorType],
                One(receiver, name).Attributes[Names.ActivityState]));
        Assert.Equal((0, 0), (One(receiver, "Whole").Status, Job(receiver).Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnErrorsRuleKeepsOnlyTheSpansThatAFaultLeft(bool defaults)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        if (defaults) job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = """[{"type":"Super.OpenTelemetry.Activities.StartSpan","level":"Errors"}]""";
        job.Run(Workflow(
            Catch<Exception>(Span("Left", Set("a", 1), new Fail(new InvalidOperationException("Bad input")) { DisplayName = "Call" }), _ => Work("Handler")),
            Span("Recovered", Catch<Exception>(new Fail(new InvalidOperationException("Bad input")), _ => Work("Repair"))),
            new Parallel { CompletionCondition = true, Branches = { Span("Stopped", new Delay { Duration = TimeSpan.FromMinutes(5) }), Work("Fast") } },
            Span("Finished", Work("Step"))));

        var span = Assert.Single(receiver.Spans, span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan");
        Assert.Equal(("Left", 2, "Canceled"), (span.Name, span.Status, span.Attributes[Names.ActivityState]));
        Assert.Equal("Left", Parent(receiver, "Call"));
        // Nobody knew yet that the span would fail.
        Assert.Equal(1L, Job(receiver).Attributes["a"]);
    }

    [Fact]
    public void AStoppedSpanIsNoErrorAndRunsNoFurtherSteps()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(new Parallel
        {
            CompletionCondition = true,
            Branches = { Span("Slow", new Delay { Duration = TimeSpan.FromMinutes(5) }, Work("Unreached")), Work("Fast") },
        }));
        var span = One(receiver, "Slow");
        Assert.Equal((0, "Canceled"), (span.Status, span.Attributes[Names.ActivityState]));
        Assert.DoesNotContain(receiver.Spans, item => item.Name == "Unreached");
    }

    [Fact]
    public void AttributesReachTheInnermostSpanOrTheJobWithTheirTypes()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(
            Set("on.job", 1),
            Span("Outer",
                // An ordinary container is not the current span, because the volume policy can leave it out.
                new Sequence { DisplayName = "Steps", Activities = { Set("in.sequence", 2) } },
                new Parallel { Branches = { Span("Left", Set("side", "left")), Span("Right", Set("side", "right")) } },
                Set("on.root", 3, SpanTarget.Root),
                Set("order", "first"), Set("order", "second"),
                new AddSpanAttributes
                {
                    Attributes = Rows(("flag", true), ("long", 5_000_000_000), ("ratio", 0.25), ("single", 0.1f), ("amount", 12.50m), ("exact", 1234567890123456789012.3m),
                        ("text", "a"), ("nothing", null), ("infinite", double.PositiveInfinity), ("list", new[] { 1, 2 }), ("day", DayOfWeek.Friday)),
                })));

        Assert.Empty(job.Warnings);
        var root = Job(receiver).Attributes;
        var outer = One(receiver, "Outer").Attributes;
        Assert.Equal((1L, 3L), (root["on.job"], root["on.root"]));
        Assert.Equal((2L, "second"), (outer["in.sequence"], outer["order"]));
        Assert.Equal(("left", "right"), (One(receiver, "Left").Attributes["side"], One(receiver, "Right").Attributes["side"]));
        Assert.DoesNotContain("side", outer.Keys);
        Assert.Equal([true, 5_000_000_000L, 0.25, 0.1, 12.5, "1234567890123456789012.3", "a", "Infinity", "[1,2]", "Friday"],
            new[] { "flag", "long", "ratio", "single", "amount", "exact", "text", "infinite", "list", "day" }.Select(name => outer[name]));
        Assert.DoesNotContain("nothing", outer.Keys);
    }

    [Fact]
    public void AnObjectBecomesJsonEvenIfItCannotDescribeItself()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(Span("Order", new AddSpanAttributes { Attributes = Rows(("order", new Order(7)), ("total", 12)) })));
        var span = One(receiver, "Order").Attributes;
        Assert.Equal(("{\"Number\":7}", 12L), (span["order"], span["total"]));
        Assert.Empty(job.Warnings);
    }

    private sealed class Order(int number)
    {
        public int Number { get; } = number;
        public override string ToString() => throw new InvalidOperationException("synthetic");
    }

    [Fact]
    public void EveryRoundOfALoopHasASpanWithItsOwnValues()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // Only the default selection, which samples ordinary activities.
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        var item = new DelegateInArgument<int>("item");
        var span = new StartSpan
        {
            Name = new InArgument<string>(context => "Order " + item.Get(context)),
            Activities = { new AddSpanAttributes { Attributes = new() { ["order"] = new InArgument<int>(context => item.Get(context)) } } },
        };
        job.Run(Workflow(new ParallelForEach<int> { Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, 50)), Body = new() { Argument = item, Handler = span } }));
        var spans = receiver.Spans.Where(static span => span.Name.StartsWith("Order ", StringComparison.Ordinal) && span.Kind == 1).ToArray();
        Assert.Equal(50, spans.Length);
        Assert.All(spans, span => Assert.Equal(span.Name, "Order " + span.Attributes["order"]));
    }

    [Fact]
    public void AStepInsideReplacesAnAttributeOfItsStartSpanAndNeverOneOfSuper()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var span = Span("Work", new LinkTraceFromItem { SpecificContent = new(_ => Item()), QueueName = "Invoices" },
            Set("stage", "done"), Set(Names.MessagingDestinationName, "Mine"));
        span.Attributes = Rows(("stage", "started"));
        job.Run(Workflow(span));
        // The span processes a queue item now, but its name is still the one in the workflow.
        var received = One(receiver, "Work");
        Assert.Equal((5, "done", "Invoices"), (received.Kind, received.Attributes["stage"], received.Attributes[Names.MessagingDestinationName]));
        Assert.Single(received.Links);
    }

    private static Dictionary<string, object> Item() => new() { ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01" };

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, null)]
    [InlineData(false, true, null)]
    [InlineData(false, false, "logs/dup")]
    [InlineData(true, true, "logs")]
    public void RecordExceptionInACatchAddsAnEventAndKeepsTheException(bool messages, bool failed, string? signal)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        if (messages) job.Settings[Keys.CaptureExceptionMessages] = true;
        var error = new InvalidOperationException("Card 4111111111111111 declined");
        string? before = null, after = null;
        using (new Variables(("OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN", signal)))
            job.Run(Workflow(Catch<Exception>(
                Catch<Exception>(new Fail(error), problem => new Sequence
                {
                    Activities =
                    {
                        new Note(problem, seen => before = seen.StackTrace),
                        Span("Handle", Keep(problem, failed)),
                        new Note(problem, seen => after = seen.StackTrace),
                        new Rethrow(),
                    }
                }),
                problem => new Note(problem, seen => Assert.Same(error, seen)))));

        // The same exception with the same stack goes on to the outer handler.
        Assert.NotNull(before);
        Assert.Equal(before, after);
        Assert.StartsWith(before, error.StackTrace);
        Assert.Contains(nameof(Fail), error.StackTrace);

        var span = One(receiver, "Handle");
        Assert.Equal(failed ? 2 : 0, span.Status);
        Assert.Equal(failed ? BadInput : null, span.Attributes.GetValueOrDefault(Names.ErrorType));
        Assert.Equal(0, Job(receiver).Status);
        if (signal == "logs") Assert.Empty(span.Events);
        else
        {
            var recorded = Assert.Single(span.Events);
            Assert.Equal("exception", recorded.Get<string>("name"));
            var expected = new Dictionary<string, object> { [Names.ExceptionType] = BadInput, [Names.FaultKind] = "System" };
            if (messages) expected[Names.ExceptionMessage] = "Card 411111******1111 declined";
            // No stack trace in any case.
            Assert.Equal(expected, recorded.Attributes);
        }
    }

    [Fact]
    public void RecordExceptionWithoutAStartSpanChangesTheJob()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(new RecordException { Exception = new(_ => null!) },
            Catch<Exception>(new Fail(), error => Keep(error, failed: true))));
        var root = Job(receiver);
        Assert.Equal((2, BadInput, "Closed"), (root.Status, root.Attributes[Names.ErrorType], root.Attributes[Names.RunOutcome]));
        Assert.Single(root.Events);
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public void AnInputThatFailsShowsTheStepAndFailsTheWorkflow()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        Assert.Throws<FormatException>(() => job.Run(Workflow(Span("Work",
            new AddSpanEvent { DisplayName = "Broken event", EventName = new InArgument<string>(_ => Unreadable()) }))));
        var step = One(receiver, "Broken event");
        Assert.Equal((2, "Work", false), (step.Status, Parent(receiver, "Broken event"), step.Attributes[Names.ActivityStarted]));
    }

    private static string Unreadable() => throw new FormatException();

    [Theory]
    [InlineData("", "needs a name")]
    [InlineData(" ", "needs a name")]
    [InlineData("error.type", "Record Exception")]
    [InlineData("exception.message", "'exception.'")]
    [InlineData("otel.status_code", "'otel.'")]
    [InlineData("UiPath.job", "'uipath.'")]
    [InlineData(TelemetrySchema.Prefix + "job.key", "'" + TelemetrySchema.Prefix + "'")]
    public void AReservedNameIsAValidationErrorInEveryActivity(string name, string expected)
    {
        var span = Span("Work");
        span.Attributes = Rows((name, 1));
        foreach (var step in new Activity[] { span, Set(name, 1), new AddSpanEvent { EventName = "Event", Attributes = Rows((name, 1)) } })
        {
            var result = System.Activities.Validation.ActivityValidationServices.Validate(new Sequence { Activities = { step } });
            Assert.Contains(expected, Assert.Single(result.Errors).Message);
        }
    }

    [Fact]
    public void OtherMistakesAreValidationErrorsToo()
    {
        static string[] Errors(Activity step) => System.Activities.Validation.ActivityValidationServices
            .Validate(new Sequence { Activities = { step } }).Errors.Select(static error => error.Message).ToArray();
        Assert.Contains("value expression", Assert.Single(Errors(new AddSpanAttributes { Attributes = new() { ["a"] = null! } })));
        Assert.Contains("128", Assert.Single(Errors(new AddSpanAttributes { Attributes = Rows([.. Enumerable.Range(0, 129).Select(i => ($"a{i}", (object?)i))]) })));
        Assert.Contains("Root", Assert.Single(Errors(new AddSpanAttributes { Target = (SpanTarget)7 })));
        Assert.Equal(2, Errors(new StartSpan { Kind = (SpanKind)7 }).Length);
        Assert.Contains("non-null", Assert.Single(Errors(Span("Work", [null!]))));
        Assert.Single(Errors(new AddSpanEvent()));
        Assert.Single(Errors(new RecordException()));
        Assert.Empty(Errors(new AddSpanAttributes { Attributes = null! }));
    }

    [Theory]
    [InlineData("dormant")]
    [InlineData("missing")]
    [InlineData("disabled")]
    [InlineData("disabled without Super Initialize")]
    [InlineData("unsampled")]
    public void WithoutADestinationTheStepsRunAndOneWarningExplainsIt(string reason)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(reason == "dormant" ? null : receiver.Address);
        var error = new InvalidOperationException("Bad input");
        var ran = new List<string>();
        var workflow = Workflow(
            Span("Work", new Note(_ => ran.Add("First")), Set("a", 1), new AddSpanEvent { EventName = "Event" }),
            Catch<Exception>(Span("Attempt", new Fail(error)), problem => new Sequence
            {
                Activities = { Keep(problem, failed: true), new Note(problem, seen => { Assert.Same(error, seen); ran.Add("Caught"); }) }
            }));
        if (reason is "missing" or "disabled without Super Initialize") workflow.Activities.RemoveAt(0);
        if (reason == "unsampled") ((SuperInitialize)workflow.Activities[0]).TraceParent = new("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00");
        using (new Variables(("SUPER_DISABLED", reason.StartsWith("disabled") ? "true" : null))) job.Run(workflow);

        Assert.Equal(["First", "Caught"], ran);
        Assert.Empty(receiver.Spans);
        Assert.Equal(reason is "dormant" or "missing" ? 1 : 0, job.Robot.Entries.Count(entry => entry.Message.Contains(CustomSpans.DiagnosticCode)));
    }

    [Theory]
    [InlineData("""{"successPercent":0,"slowest":0}""", true)]
    [InlineData("""{"successPercent":0,"slowest":0,"include":["*.WriteLine"],"maxDepth":0,"minDurationMs":60000}""", true)]
    [InlineData("""{"successPercent":0,"slowest":0,"bufferEvents":1}""", true)]
    [InlineData("""{"successPercent":100}""", true)]
    // The root activity and one of the spans fit.
    [InlineData("""{"successPercent":0,"slowest":0,"perJob":2}""", false)]
    public void SamplingKeepsARequestedSpanWithinTheLimitsOfTheRun(string policy, bool all)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[SuperExtensionsSettingKeys.VolumePolicy] = policy;
        job.Run(Workflow([.. Enumerable.Range(0, 20).Select(i => Work($"Step {i}")), .. Enumerable.Range(0, 4).Select(i => Span($"Span {i}", Set("index", i)))]));
        var spans = receiver.Spans.Where(span => span.Name.StartsWith("Span ", StringComparison.Ordinal)).ToArray();
        Assert.InRange(spans.Length, all ? 4 : 0, all ? 4 : 2);
        Assert.All(spans, span => Assert.Equal(span.Name, "Span " + span.Attributes["index"]));
    }

    [Theory]
    [InlineData("""[{"type":"Super.OpenTelemetry.Activities.StartSpan","level":"Off"}]""")]
    [InlineData("""[{"displayName":"Scope of Work","level":"Errors"}]""")]
    public void ARuleCanHideASpanAndItsAttributesMoveToTheNextOne(string rules)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = rules;
        job.Run(Workflow(Span("Work", Work("Step"), Set("a", 1))));
        Assert.DoesNotContain(receiver.Spans, span => span.Name == "Work");
        Assert.Equal("Main", Parent(receiver, "Step"));
        Assert.Equal(1L, Job(receiver).Attributes["a"]);
    }

    // A loop can hide more spans than the tree has room for requests.
    [Theory]
    [InlineData("Off")]
    [InlineData("Errors")]
    public void HiddenSpansLeaveRoomForLaterOnes(string level)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = $$"""[{"displayName":"Scope of Hidden","level":"{{level}}"}]""";
        job.Run(Workflow(new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(static _ => Enumerable.Range(0, SpanTree.MaxOpen + 1)),
            Body = new() { Handler = Span("Hidden") },
        }, Span("Visible", Set("a", 1), new AddSpanEvent { EventName = "Checked" })));
        Assert.DoesNotContain(receiver.Spans, static span => span.Name.Contains("Hidden"));
        var visible = One(receiver, "Visible");
        Assert.Equal(1L, visible.Attributes["a"]);
        Assert.Equal("Checked", Assert.Single(visible.Events).Get<string>("name"));
    }

    [Fact]
    public void ACaptureLevelAppliesToTheSteps()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        SetCaptureLevel Scope(ActivityTelemetryLevel level) => new()
        {
            Level = level,
            Body = new()
            {
                Handler = new Sequence
                {
                    Activities = { Set("from." + level, 1), Catch<Exception>(new Fail(), error => Keep(error)) }
                }
            }
        };
        job.Run(Workflow(Span("Work", Scope(ActivityTelemetryLevel.Off), Scope(ActivityTelemetryLevel.Errors), Scope(ActivityTelemetryLevel.Span))));
        var span = One(receiver, "Work");
        Assert.Equal(["from.Span"], span.Attributes.Keys.Where(static key => key.StartsWith("from.", StringComparison.Ordinal)));
        // An exception is a failure, so the level Errors keeps it.
        Assert.Equal(2, span.Events.Length);
    }

    [Fact]
    public void TextPassesTheRedactionPolicyOfTheRun()
    {
        const string card = "4111111111111111", masked = "411111******1111";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var span = Span("Pay " + card, new AddSpanEvent { EventName = "Paid " + card, Attributes = Rows(("card", card), ("apiKey", "synthetic")) });
        span.Attributes = Rows(("note", "Card " + card), ("number", 4111111111111111), ("password", "synthetic"), ("reply", "Sent synthetic-credential"));
        using (new Variables(("OTEL_EXPORTER_OTLP_HEADERS", "x-key=synthetic-credential")))
            job.Run(Workflow(span, Span("synthetic-credential")));

        var received = One(receiver, "Pay " + masked);
        Assert.Equal(("Card " + masked, masked), (received.Attributes["note"], received.Attributes["number"]));
        Assert.DoesNotContain("password", received.Attributes.Keys);
        Assert.Equal("Configuration details withheld.", received.Attributes["reply"]);
        One(receiver, "Configuration details withheld.");
        var paid = Assert.Single(received.Events);
        Assert.Equal("Paid " + masked, paid.Get<string>("name"));
        Assert.Equal(new() { ["card"] = masked }, paid.Attributes);
    }

    // Cut to its first part, partly replaced by a rule or escaped in a document, it is not recognizable any more.
    [Theory]
    [InlineData("long", false)]
    [InlineData("long", true)]
    [InlineData("rule", false)]
    [InlineData("document", false)]
    public void NoPartOfACredentialLeavesWithACustomSpan(string form, bool messages)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address) { Settings = { [Keys.CaptureExceptionMessages] = messages ? "true" : "false" } };
        var credential = form switch
        {
            "long" => "part-" + new string('x', 4000),
            "rule" => "part-one jane.doe@example.com part-two",
            _ => "part-\"one\"\\part-two",
        };
        object value = form == "document" ? new { Reply = credential } : "Sent " + credential;
        var error = new InvalidOperationException("Failed " + credential);
        var step = Span("Work", Set("note", value), new AddSpanEvent { EventName = "Got " + credential, Attributes = Rows(("reply", value)) },
            Catch<Exception>(new Fail(error), problem => Keep(problem)));
        job.Run(Workflow(new Learn(credential), step, Span("Got " + credential)));

        Assert.All(receiver.Requests, request => Assert.DoesNotContain("part-", Encoding.UTF8.GetString(request.Body)));
        var span = One(receiver, "Work");
        Assert.Contains("Configuration details withheld.", span.Attributes["note"].ToString());
        Assert.Equal(2, span.Events.Length);
        One(receiver, "Configuration details withheld.");
    }

    // The filter did not know the credential yet. Later, only a whole text can still show it.
    [Theory]
    [InlineData("short", Found, Found, Found)]
    [InlineData("long", Found, Unsure, Unsure)]
    [InlineData("rule", Unsure, Unsure, Unsure)]
    [InlineData("document", Found, Unsure, Found)]
    public void ACredentialThatTheWorkflowLearnsLaterStaysOutToo(string form, string name, string text, string message)
    {
        const string card = "4111111111111111", masked = "411111******1111";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address) { Settings = { [Keys.CaptureExceptionMessages] = "true" } };
        var credential = form switch
        {
            "long" => "part-" + new string('x', 4000),
            "rule" => "part-one jane.doe@example.com part-two",
            _ => "part-one-two",
        };
        object value = form == "document" ? new { Reply = credential } : "Sent " + credential;
        var span = Span("Got " + credential,
            new AddSpanEvent { EventName = "Got " + credential, Attributes = Rows(("reply", value), ("kept", "yes")) },
            new RecordException { Exception = new InArgument<Exception>(_ => new InvalidOperationException("Failed " + credential)) },
            Set("reply", value, SpanTarget.Root), new Learn(credential), Set("later", "Paid with " + card));
        span.DisplayName = "Scope";
        span.Attributes = Rows(("reply", value), ("kept", "yes"), ("count", 3), ("day", new DateTime(2026, 12, 24)), ("card", card));
        job.Run(Workflow(span, Span("Next")));

        Assert.All(receiver.Requests, request => Assert.DoesNotContain("part-", Encoding.UTF8.GetString(request.Body)));
        var received = One(receiver, name);
        Assert.Equal((text, "yes", 3L, "2026-12-24T00:00:00.0000000"), (received.Attributes["reply"], received.Attributes["kept"],
            received.Attributes["count"], received.Attributes["day"]));
        // Nobody can tell anymore that the masked text was a card. The later step already knew the credential.
        Assert.Equal((Unsure, "Paid with " + masked), (received.Attributes["card"], received.Attributes["later"]));
        Assert.Equal(text, Job(receiver).Attributes["reply"]);
        Assert.Equal(2, received.Events.Length);
        Assert.Equal((name, text, "yes"), (received.Events[0].Get<string>("name"), received.Events[0].Attributes["reply"], received.Events[0].Attributes["kept"]));
        Assert.Equal(message, received.Events[1].Attributes["exception.message"]);
    }

    // By default a span waits for the end of the run. A workflow often reads a password after it built an address.
    [Fact]
    public void APasswordThatTheWorkflowReadsLaterStaysOutOfTheSpansThatWait()
    {
        const string password = "vault-canary-value", address = "https://host/?p=" + password;
        string cut = new string('a', ValueRedaction.DefaultMaxLength - 5) + password;
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings.Remove(SuperExtensionsSettingKeys.VolumePolicy);
        job.Settings[Keys.CaptureArguments] = job.Settings[Keys.CaptureExceptionMessages] = true;
        job.Settings[SecurityActivityMap.SettingKey] = $$"""{"{{SecurityActivityMap.TypeName(typeof(ReadPassword))}}":"credential.read"}""";
        job.Run(Workflow(Work("Open", address), Work("Count", "3 invoices"), Work("Long", cut), Work("Use " + password),
            Span("Request", Set("address", address), Set("count", "3 invoices"), Set("long", cut), Set(password, 1),
                new AddSpanEvent { EventName = "Sent", Attributes = Rows((password, 1), ("count", 3)) }),
            Catch<Exception>(new Fail(new InvalidOperationException("Refused " + password)) { DisplayName = "Fail" }, _ => new Sequence()),
            new Delay { DisplayName = "Wait", Duration = TimeSpan.FromMilliseconds(1) }, new ReadPassword { DisplayName = "Read", Value = password },
            new ReadPassword { Value = "Duration" }, Work("Later", address)));

        Assert.All(receiver.Requests, request => Assert.DoesNotContain("vault", Encoding.UTF8.GetString(request.Body)));
        object? Message(string name) => One(receiver, name).Attributes[Names.ArgumentPrefix + "Message"];
        Assert.Equal([Unsure, "3 invoices", Unsure, "https://host/?p=[redacted:secret]"], new[] { "Open", "Count", "Long", "Later" }.Select(Message));
        One(receiver, Unsure);
        Assert.Equal(Unsure, One(receiver, "Fail").StatusMessage);
        var span = One(receiver, "Request");
        Assert.Equal([Unsure, "3 invoices", Unsure], new[] { "address", "count", "long" }.Select(name => span.Attributes[name]));
        Assert.Equal("count", Assert.Single(Assert.Single(span.Events).Attributes).Key);
        Assert.DoesNotContain(Names.ArgumentPrefix + "Duration", One(receiver, "Wait").Attributes.Keys);
    }

    private sealed class ReadPassword : CodeActivity<System.Security.SecureString>
    {
        internal required string Value { get; init; }
        protected override System.Security.SecureString Execute(CodeActivityContext context) => new System.Net.NetworkCredential("", Value).SecurePassword;
    }

    [Fact]
    public void AnAllowListAndDropModeApply()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"drop","patterns":["hidden"],"properties":["kept","dropped"]}""";
        var span = Span("hidden name", new AddSpanEvent { EventName = "hidden event" });
        span.Attributes = Rows(("kept", "yes"), ("dropped", "hidden"), ("unlisted", "no"));
        job.Run(Workflow(span));
        // Without a name of its own the span has the filtered display name, like any activity.
        var received = One(receiver, ValueRedaction.RedactedValue);
        Assert.Equal(["kept"], received.Attributes.Keys.Intersect(["kept", "dropped", "unlisted"]));
        Assert.Empty(received.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PrivateStepsAddNoText(bool container)
    {
        const string secret = "Synthetic secret";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.CaptureExceptionMessages] = true;
        Activity Hide(Activity step)
        {
            if (container) return new Sequence { DisplayName = "Private: container", Activities = { step } };
            step.DisplayName = "Private: step";
            return step;
        }
        var span = Span(secret, Work("Step"));
        span.Kind = SpanKind.Client;
        span.Attributes = Rows(("a", secret));
        job.Run(Workflow(Hide(span), Hide(Set("a", secret)), Hide(new AddSpanEvent { EventName = secret }),
            Catch<Exception>(new Fail(), error => Hide(Keep(error))),
            // The exception of a private step stays private where the workflow records it.
            Catch<Exception>(Hide(new Fail(new InvalidOperationException(secret))), error => Keep(error))));

        Assert.Equal(container ? "Scope of " + secret : "Private: step", Assert.Single(receiver.Spans, static item => item.Kind == 3).Name);
        var root = Job(receiver);
        Assert.DoesNotContain("a", root.Attributes.Keys);
        Assert.Equal(2, root.Events.Length);
        Assert.All(root.Events, item => Assert.Equal([Names.ExceptionType, Names.FaultKind], item.Attributes.Keys.Order()));
        Assert.DoesNotContain(secret, string.Join(' ', receiver.Spans.SelectMany(static item => item.Attributes.Values.Append(item.StatusMessage))));
    }

    [Theory]
    [InlineData("step")]
    [InlineData("container")]
    [InlineData("public")]
    public void TheCausesOfAPrivateExceptionStayPrivateToo(string source)
    {
        const string secret = "Synthetic secret";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.CaptureExceptionMessages] = true;
        Activity Throw(Exception error)
        {
            var step = new Fail(error) { DisplayName = source == "step" ? "Private: step" : "Step" };
            return source == "container" ? new Sequence { DisplayName = "Private: container", Activities = { step } } : step;
        }
        static RecordException Cause(DelegateInArgument<Exception> error, Func<Exception, Exception> cause) =>
            new() { Exception = new InArgument<Exception>(context => cause(error.Get(context))) };
        var wrapped = new FormatException("Wrapper", new InvalidOperationException("Middle", new TimeoutException(secret)));
        var group = new AggregateException(new InvalidOperationException("First"), new FormatException("Second", new TimeoutException(secret)));
        job.Run(Workflow(
            Catch<Exception>(Throw(wrapped), error => Cause(error, static error => error.InnerException!)),
            Catch<Exception>(Throw(wrapped), error => Cause(error, static error => error.GetBaseException())),
            Catch<Exception>(Throw(group), error => Cause(error, static error => ((AggregateException)error).InnerExceptions[1])),
            Catch<Exception>(Throw(group), error => Cause(error, static error => ((AggregateException)error).InnerExceptions[1].InnerException!))));

        var recorded = Job(receiver).Events;
        Assert.Equal([BadInput, "System.TimeoutException", "System.FormatException", "System.TimeoutException"],
            recorded.Select(static item => item.Attributes[Names.ExceptionType]));
        Assert.Equal(source == "public" ? ["Middle", secret, "Second", secret] : new string?[4],
            recorded.Select(static item => (string?)item.Attributes.GetValueOrDefault(Names.ExceptionMessage)));
    }

    [Theory]
    [InlineData("Use the server", true)]
    [InlineData("Private: use the server", false)]
    public void ABodyThatFollowsTheRulesOfTheProjectCanAddText(string name, bool visible)
    {
        const string text = "Synthetic text";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Settings[Keys.CaptureExceptionMessages] = true;
        PassingScope Scope(params Activity[] steps)
        {
            var body = new Sequence { DisplayName = "Body" };
            foreach (var step in steps) body.Activities.Add(step);
            return new() { DisplayName = name, Body = new() { Handler = body } };
        }
        Fail Throw() => new(new InvalidOperationException(text));
        job.Run(Workflow(Scope(Set("a", text), Catch<Exception>(Throw(), error => Keep(error))),
            Catch<Exception>(Scope(Throw()), error => Keep(error))));

        var root = Job(receiver);
        Assert.Equal(visible ? text : null, root.Attributes.GetValueOrDefault("a"));
        Assert.Equal(2, root.Events.Length);
        // The scope itself stays private, and it throws the second exception again.
        Assert.Equal([visible ? text : null, null], root.Events.Select(static item => (string?)item.Attributes.GetValueOrDefault(Names.ExceptionMessage)));
    }

    [Theory]
    [InlineData("Start Span", true)]
    [InlineData("Add Span Attributes", true)]
    [InlineData("Add Span Event", true)]
    [InlineData("Record Exception", true)]
    [InlineData("none", false)]
    public void OneOfTheActivitiesIsEnoughToRecordNestingAndFaults(string added, bool recorded)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address, summary: true);
        Activity step = added switch
        {
            "Start Span" => Span("Unrelated"),
            "Add Span Attributes" => Set("a", 1),
            "Add Span Event" => new AddSpanEvent { EventName = "Event" },
            "Record Exception" => new RecordException { Exception = new(_ => null!) },
            _ => Work("Unrelated"),
        };
        var round = new DelegateInArgument<int>("round");
        var workflow = Workflow(Catch<Exception>(new Fail { DisplayName = "Call" }, static _ => Work("Handled")), step,
            new ParallelForEach<int>
            {
                Values = new InArgument<IEnumerable<int>>(static _ => Enumerable.Range(0, 2)),
                Body = new()
                {
                    Argument = round,
                    Handler = new Sequence
                    {
                        DisplayName = "Round",
                        // One round continues while the other is still open.
                        Activities = { new Delay { Duration = new InArgument<TimeSpan>(context => TimeSpan.FromMilliseconds(round.Get(context) * 200)) }, Work("In round") },
                    }
                },
            });
        // No selection under Additional events.
        workflow.Activities[0] = new SuperInitialize();
        job.Run(workflow);

        var failed = One(receiver, "Call");
        Assert.Equal((2, recorded ? BadInput : SpanTree.OtherError), (failed.Status, failed.Attributes[Names.ErrorType]));
        Assert.Equal(recorded ? 1 : 0, failed.Events.Length);
        // Without the hierarchy the parent depends on the timing.
        if (recorded) Assert.Equal(2, receiver.Spans.Where(static span => span.Name == "In round").Select(static span => span.ParentId).Distinct().Count());
        // The run summary counts them as well, and nothing asks for a selection.
        Assert.Equal(recorded, Job(receiver).Attributes.ContainsKey(Names.RunExceptionsHandled));
        Assert.Equal(recorded ? 0 : 1, job.Warnings.Count(static warning => warning.Contains("SUPER-D010")));
    }

    [Fact]
    public void ASpanHasRoomForALimitedNumberOfAttributesAndEvents()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        var span = Span("Work");
        for (int i = 0; i < 130; i++)
        {
            span.Activities.Add(Set($"a{i}", i));
            span.Activities.Add(new AddSpanEvent { EventName = $"Event {i}" });
        }
        // An existing name needs no more room.
        span.Activities.Add(Set("a0", "again"));
        var large = Span("Large");
        for (int i = 0; i < 128; i++)
        {
            large.Activities.Add(Set($"a{i}", new string('x', 1000)));
            large.Activities.Add(new AddSpanEvent { EventName = $"Event {i}", Attributes = Rows(("text", new string('x', 1000))) });
        }
        job.Run(Workflow(span, large));

        var received = One(receiver, "Work");
        Assert.Equal(128, received.Attributes.Keys.Count(static key => key[0] == 'a' && char.IsAsciiDigit(key[1])));
        Assert.Equal("again", received.Attributes["a0"]);
        Assert.Equal(128, received.Events.Length);
        received = One(receiver, "Large");
        Assert.InRange(received.Attributes.Count + received.Events.Length, 190, 210);
        Assert.Single(job.Warnings, static warning => warning.Contains(CustomSpans.DiagnosticCode));
    }

    /// <summary>Ends like MCP Client Scope. It handles a fault of its body and throws the exception again.</summary>
    private sealed class PassingScope : NativeActivity, ISuppressArgumentCapture, IOpenBody
    {
        private readonly Variable<Exception?> _failure = new();
        public ActivityAction? Body { get; set; }
        bool IOpenBody.IsBody(Activity child) => ReferenceEquals(child, Body?.Handler);

        protected override void CacheMetadata(NativeActivityMetadata metadata)
        {
            base.CacheMetadata(metadata);
            metadata.AddImplementationVariable(_failure);
        }

        protected override void Execute(NativeActivityContext context) => context.ScheduleAction(Body, OnBody, OnFault);

        private void OnFault(NativeActivityFaultContext context, Exception failure, ActivityInstance body)
        {
            _failure.Set(context, failure);
            context.CancelChild(body);
            context.HandleFault();
        }

        private void OnBody(NativeActivityContext context, ActivityInstance body)
        {
            if (_failure.Get(context) is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>The run learns a credential of its settings, or a secret that the workflow has read.</summary>
    internal sealed class Learn(string credential, bool read = false) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
            var run = (RunConfiguration)SuperExtensions.SettingsForRun(context);
            if (read) run.Secrets.Add(credential);
            else run.Protect(credential);
        }
    }

    private sealed class Note(Action<Exception> action) : CodeActivity
    {
        internal Note(DelegateInArgument<Exception> error, Action<Exception> action) : this(action) => Error = new InArgument<Exception>(error);
        public InArgument<Exception>? Error { get; set; }
        protected override void Execute(CodeActivityContext context) => action(Error?.Get(context)!);
    }
}

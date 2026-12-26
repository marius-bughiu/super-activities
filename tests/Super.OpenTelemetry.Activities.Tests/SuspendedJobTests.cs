using System.Activities;
using System.Activities.Statements;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>The spans of a job that is saved, released and continued by another host, as a collector receives them.</summary>
public sealed class SuspendedJobTests
{
    private const string Trace = "0af7651916cd43dd8448eb211c80319c", Span = "b7ad6b7169203331";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EachPartSendsItsOwnJobSpanWithALinkToThePartBeforeIt(bool caller)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // One definition per host, as on different Robots.
        Activity Definition()
        {
            var root = Workflow(Work("First"), new WaitForSignal { DisplayName = "Wait" }, Work("Second"),
                new WaitForSignal { DisplayName = "Wait again" }, Work("Third"));
            if (caller) ((SuperInitialize)root.Activities[0]).TraceParent = new($"00-{Trace}-{Span}-01");
            return root;
        }

        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        int parts = receiver.Spans.Count(span => span.Kind == 2);
        Assert.Equal(1, parts);
        for (int i = 0; i < 2; i++) await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);

        var spans = receiver.Spans;
        var trace = caller ? Trace : job.Id.ToString("N");
        Assert.All(spans, span => Assert.Equal(trace, span.TraceId));
        Assert.Distinct(spans.Select(span => span.Id));

        var segments = spans.Where(span => span.Kind == 2).ToArray();
        Assert.Equal([1L, 2L, 3L], segments.Select(span => span.Attributes[Names.RunSegment]));
        Assert.All(segments, span => Assert.Equal(("Order entry", caller ? Span : null), (span.Name, span.ParentId)));
        // Only the last part knows how the job ended. The others say that they were suspended.
        Assert.Equal([true, true, null], segments.Select(span => span.Attributes.GetValueOrDefault(Names.RunSuspended)));
        Assert.Equal([null, null, "Closed"], segments.Select(span => span.Attributes.GetValueOrDefault(Names.RunOutcome)));
        Assert.All(segments, span => Assert.Equal(0, span.Status));
        Assert.Empty(segments[0].Links);
        for (int i = 1; i < segments.Length; i++)
            Assert.Equal((trace, segments[i - 1].Id), Assert.Single(segments[i].Links) is var link ? (link.TraceId, link.SpanId) : default);

        // Each finished step is below the part that ran it.
        var parents = spans.ToDictionary(span => span.Id, span => span.ParentId);
        foreach (var (name, segment) in new[] { ("First", 0), ("Second", 1), ("Third", 2) })
        {
            var span = Assert.Single(spans, span => span.Name == name);
            while (parents.GetValueOrDefault(span.Id) is { } parent && spans.FirstOrDefault(s => s.Id == parent) is { } above) span = above;
            Assert.Equal(segments[segment].Id, span.Id);
        }
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public async Task ThePartBeforeKeepsItsLinkOnAFullJobSpan()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // Without a visible container the job span gets the links of the queue items.
        job.Settings[SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"Main","level":"Off"}]""";
        Activity Definition()
        {
            var root = Workflow(new WaitForSignal { DisplayName = "Wait" });
            for (int i = 0; i < SpanTree.MaxLinks; i++)
                root.Activities.Add(new LinkTraceFromItem { SpecificContent = new(_ => Item()) });
            return root;
        }

        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);

        var segments = receiver.Spans.Where(span => span.Kind == 2).ToArray();
        Assert.Equal(2, segments.Length);
        Assert.Equal(SpanTree.MaxLinks, segments[1].Links.Length);
        Assert.Equal((job.Id.ToString("N"), segments[0].Id), (segments[1].Links[0].TraceId, segments[1].Links[0].SpanId));
    }

    // The open activities with the instance and the definition of the Start Span.
    private const string SavedSpans = """\{"\d+":\{"Activity":"1"\},"(\d+)":\{"Activity":"([\d.]+)","Parent":"\d+","Name":"[^"]+".+?\}\}""";

    [Fact]
    public async Task AnOpenStartSpanEndsWithEachPartAndKeepsItsNameAndKind()
    {
        const string name = "Approve order";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // The new host must not need the rest of the trace, and the name is not in the definition.
        Activity Definition() => Workflow(new StartSpan
        {
            Name = new InArgument<string>(_ => name),
            Kind = SpanKind.Producer,
            Attributes = new() { ["request"] = new InArgument<int>(7) },
            Activities =
            {
                Work("First"), new AddSpanEvent { EventName = "Asked" }, new WaitForSignal { DisplayName = "Wait" },
                new AddSpanAttributes { Attributes = new() { ["answer"] = new InArgument<string>("yes") } }, Work("Second"),
            }
        });

        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        Assert.Contains($"\"Name\":\"{name}\"", Regex.Match(store.Export(id), SavedSpans).Value);
        await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);

        var spans = receiver.Spans;
        var parts = spans.Where(span => span.Name == name).ToArray();
        Assert.Equal(["Executing", "Closed"], parts.Select(span => span.Attributes[Names.ActivityState]));
        Assert.All(parts, span => Assert.Equal((4, 0), (span.Kind, span.Status)));
        Assert.Equal(parts.Select(span => span.Id), new[] { "First", "Second" }.Select(step => Assert.Single(spans, span => span.Name == step).ParentId));
        // Attributes and events belong to the part in which the workflow added them.
        Assert.Equal((7L, "yes"), (parts[0].Attributes["request"], parts[1].Attributes["answer"]));
        Assert.Equal([1, 0], parts.Select(span => span.Events.Length));
        Assert.DoesNotContain("answer", parts[0].Attributes.Keys);
        Assert.DoesNotContain("request", parts[1].Attributes.Keys);
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public async Task AStartSpanKeepsItsNameInAPartThatOnlyRunsStepsDeepInsideIt()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        static Sequence Waiting(int number) => new() { DisplayName = $"Round {number}", Activities = { new WaitForSignal { DisplayName = $"Wait {number}" }, Work($"Step {number}") } };
        // No record of the second and the third part names the span itself.
        Activity Definition() => Workflow(new StartSpan
        {
            Name = new InArgument<string>(_ => "Approve order"), Kind = SpanKind.Producer,
            Activities = { new Sequence { DisplayName = "Steps", Activities = { Waiting(1), Waiting(2), Waiting(3) } }, Work("Last") }
        });

        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        for (int i = 0; i < 3; i++) await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);

        var spans = receiver.Spans.Where(span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan").ToArray();
        Assert.Equal(Enumerable.Repeat(("Approve order", 4), 4), spans.Select(span => (span.Name, span.Kind)));
        Assert.Equal(["Executing", "Executing", "Executing", "Closed"], spans.Select(span => span.Attributes[Names.ActivityState]));
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public async Task SpansThatRunSideBySideStayApartInTheNextParts()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        Activity Definition()
        {
            var item = new DelegateInArgument<string>("item");
            return Workflow(new ParallelForEach<string>
            {
                DisplayName = "Items", Values = new InArgument<IEnumerable<string>>(_ => new[] { "A", "B", "C" }),
                Body = new ActivityAction<string>
                {
                    Argument = item,
                    Handler = new StartSpan
                    {
                        Name = new InArgument<string>(context => "Item " + item.Get(context)),
                        Activities =
                        {
                            new Sequence
                            {
                                DisplayName = "Steps",
                                Activities =
                                {
                                    new WaitFor { DisplayName = "Wait", Signal = new InArgument<string>(context => "1" + item.Get(context)) }, Tag("first", item),
                                    new WaitFor { DisplayName = "Wait again", Signal = new InArgument<string>(context => "2" + item.Get(context)) }, Tag("second", item)
                                }
                            }
                        }
                    }
                }
            });
        }

        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        // Another order than the one in which the items started, and one of them stays idle for a while.
        foreach (string signal in new[] { "1C", "1B", "2C", "1A", "2A", "2B" })
            await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id, signal);

        var spans = receiver.Spans.Where(span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan").ToArray();
        Assert.Equal(["A", "B", "C"], spans.Take(3).Select(span => span.Name["Item ".Length..]).Order());
        // Each later part has only the span in which something happened, with the attribute that its own step added.
        Assert.Equal(["Item C", "Item B", "Item C", "Item A", "Item A", "Item B"], spans.Skip(3).Select(span => span.Name));
        Assert.Equal(["first C", "first B", "second C", "first A", "second A", "second B"],
            spans.Skip(3).Select(span => string.Join(' ', span.Attributes.Where(pair => pair.Key is "first" or "second").Select(pair => $"{pair.Key} {pair.Value}"))));
        Assert.Empty(job.Warnings);

        static AddSpanAttributes Tag(string name, DelegateInArgument<string> item) =>
            new() { Attributes = new() { [name] = new InArgument<string>(context => item.Get(context)) } };
    }

    // The masked address keeps the text around it, so nobody can find the credential in the name anymore. The next part
    // can know credentials that the first one did not.
    [Theory]
    [InlineData(false, "Approve part-one [redacted] part-two")]
    // The workflow reads the credential in the first part, before it is saved.
    [InlineData(true, "[redacted]")]
    public async Task AMaskedNameStaysInThePartThatMaskedIt(bool learns, string first)
    {
        const string credential = "part-one jane.doe@example.com part-two";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        Activity Definition()
        {
            var span = new StartSpan { Name = new InArgument<string>(_ => "Approve " + credential), Kind = SpanKind.Producer };
            if (learns) span.Activities.Add(new CustomSpanTests.Learn(credential));
            for (int i = 0; i < 2; i++) span.Activities.Add(new WaitForSignal { DisplayName = "Wait" });
            return Workflow(span);
        }
        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        Assert.Contains("\"Name\":\"[redacted]\"", Regex.Match(store.Export(id), SavedSpans).Value);
        for (int i = 0; i < 2; i++) await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);
        Assert.Equal([(first, 4), ("[redacted]", 4), ("[redacted]", 4)], receiver.Spans
            .Where(span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan").Select(span => (span.Name, span.Kind)));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData(true, "Configuration details withheld.")]
    [InlineData(false, "[redacted]")]
    public async Task TheNextPartAppliesItsOwnCredentialsAndRulesToASavedName(bool credential, string expected)
    {
        const string secret = "synthetic-credential";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        static Activity Definition() => Workflow(new StartSpan
        {
            Name = new InArgument<string>(_ => "Approve " + secret), Activities = { new WaitForSignal { DisplayName = "Wait" } }
        });
        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        // The part before knew neither of them.
        if (!credential) job.Settings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"patterns":["synthetic"]}""";
        using (credential ? new Variables(("OTEL_EXPORTER_OTLP_HEADERS", "x-key=" + secret)) : null)
            await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);
        Assert.Equal(["Approve " + secret, expected], receiver.Spans
            .Where(span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan").Select(span => span.Name));
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public async Task ACredentialThatAnotherBranchReadsLeavesTheNameOfAnIdleSpan()
    {
        const string credential = "synthetic-credential", withheld = "Configuration details withheld.";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        static Activity Definition() => Workflow(new System.Activities.Statements.Parallel
        {
            DisplayName = "Branches",
            Branches =
            {
                new StartSpan { Name = new InArgument<string>(_ => "Approve " + credential), Activities = { new WaitFor { DisplayName = "Wait", Signal = "idle" } } },
                new Sequence
                {
                    DisplayName = "Busy",
                    Activities = { new WaitFor { DisplayName = "Wait first", Signal = "read" }, new CustomSpanTests.Learn(credential), new WaitFor { DisplayName = "Wait again", Signal = "end" } }
                }
            }
        });
        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        // Nothing happens in the span while this part reads the credential.
        await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id, "read");
        Assert.Equal(withheld, Regex.Match(store.Export(id), "\"Name\":\"([^\"]+)\"").Groups[1].Value);
        // The next part does not know the credential.
        foreach (string signal in new[] { "idle", "end" })
            await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id, signal);
        Assert.Equal(["Approve " + credential, withheld], receiver.Spans
            .Where(span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan").Select(span => span.Name));
        Assert.Empty(job.Warnings);
    }

    [Fact]
    public async Task ManyOpenSpansAndUnnamedOnesContinueToo()
    {
        // The names of the inner ones come from the workflow. The outer one has none that telemetry can use.
        const int Depth = 70;
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        Activity Definition()
        {
            Activity inner = new WaitForSignal { DisplayName = "Wait" };
            for (int i = Depth; i > 0; i--)
            {
                int number = i;
                inner = new StartSpan { Name = new InArgument<string>(_ => $"Level {number}"), Kind = SpanKind.Producer, Activities = { inner } };
            }
            return Workflow(new StartSpan { DisplayName = "Unnamed", Name = new InArgument<string>(_ => " "), Kind = SpanKind.Client, Activities = { inner } });
        }
        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);

        var spans = receiver.Spans.Where(span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan").ToArray();
        Assert.Equal(2 * (Depth + 1), spans.Length);
        foreach (var name in Enumerable.Range(1, Depth).Select(i => $"Level {i}"))
            Assert.Equal([4, 4], spans.Where(span => span.Name == name).Select(span => span.Kind));
        Assert.Equal([3, 3], spans.Where(span => span.Name == "Unnamed").Select(span => span.Kind));
        Assert.Empty(job.Warnings);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"$1":null}""")]
    [InlineData("""{"$1":{"Name":"Approve"}}""")]
    [InlineData("""{"$1":{"Activity":"$2","Name":"Approve","Kind":9}}""")]
    [InlineData("""{"$1":{"Activity":"99","Name":"Approve"}}""")]
    [InlineData("""{"$1":{"Activity":"$2","Parent":"$1"}}""")]
    [InlineData("""{"$1":{"Activity":"$2","Parent":"98"},"98":{"Activity":"$2","Parent":"$1"}}""")]
    public async Task UnreadableSavedNamesLeaveTheDisplayName(string saved)
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        static Activity Definition() => Workflow(new StartSpan
        {
            Name = "Approve", Activities = { new WaitForSignal { DisplayName = "Wait" } }
        });
        var store = new MemoryInstanceStore();
        var id = await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, null);
        // The expression keeps the ID of the instance.
        store.Import(id, Regex.Replace(store.Export(id), SavedSpans, saved));
        await Part(job, new WorkflowApplication(Definition()) { InstanceStore = store }, id);
        Assert.Equal(["Approve", "Start Span"], receiver.Spans.Where(span => span.Attributes.GetValueOrDefault(Names.ActivityType) is "StartSpan")
            .Select(span => span.Name));
    }

    [Fact]
    public void AJobInOnePartHasNoneOfTheseAttributes()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        job.Run(Workflow(Work("Step")));
        var span = Assert.Single(receiver.Spans, span => span.Kind == 2);
        Assert.DoesNotContain(Names.RunSegment, span.Attributes.Keys);
        Assert.DoesNotContain(Names.RunSuspended, span.Attributes.Keys);
        Assert.Empty(span.Links);
    }

    private static Dictionary<string, object> Item() => new() { ["traceparent"] = $"00-{Trace}-{Span}-01" };

    private sealed class WaitFor : NativeActivity
    {
        public InArgument<string> Signal { get; set; } = null!;
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context) => context.CreateBookmark(Signal.Get(context));
    }

    internal static async Task<Guid> Part(TestJob job, WorkflowApplication app, Guid? saved, string signal = WaitForSignal.BookmarkName)
    {
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Extensions.Add(job.Executor);
        app.PersistableIdle = _ => PersistableIdleAction.Unload;
        app.Completed = e => { if (e.TerminationException is { } error) unloaded.TrySetException(error); };
        app.Unloaded = _ => unloaded.TrySetResult();
        app.Aborted = e => unloaded.TrySetException(e.Reason);
        if (saved is { } id)
        {
            app.Load(id, Limit);
            Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(signal, null, Limit));
        }
        else app.Run(Limit);
        // The spans of a part leave before its host reports the unload.
        await unloaded.Task.WaitAsync(Limit);
        return app.Id;
    }
}

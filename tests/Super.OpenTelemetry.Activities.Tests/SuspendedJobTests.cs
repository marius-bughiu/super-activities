using System.Activities;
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

    private const string SavedNames = """\{"(\d+)":\{"Name":"[^"]+","Kind":\d\}\}""";

    [Fact]
    public async Task AnOpenStartSpanEndsWithEachPartAndKeepsItsNameAndKind()
    {
        const string card = "4111111111111111", name = "Approve 411111******1111";
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address);
        // The new host must not need the rest of the trace, and the name is not in the definition.
        Activity Definition() => Workflow(new StartSpan
        {
            Name = new InArgument<string>(_ => "Approve " + card),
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
        // The workflow keeps its own input as it was. Super adds the filtered name.
        Assert.Contains(name, Regex.Match(store.Export(id), SavedNames).Value);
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
    [InlineData("""{"$1":null}""")]
    [InlineData("""{"$1":{"Name":null,"Kind":0}}""")]
    [InlineData("""{"$1":{"Name":"Approve","Kind":9}}""")]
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
        store.Import(id, Regex.Replace(store.Export(id), SavedNames, saved));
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

    private static async Task<Guid> Part(TestJob job, WorkflowApplication app, Guid? saved)
    {
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Extensions.Add(job.Executor);
        app.PersistableIdle = _ => PersistableIdleAction.Unload;
        app.Unloaded = _ => unloaded.TrySetResult();
        app.Aborted = e => unloaded.TrySetException(e.Reason);
        if (saved is { } id)
        {
            app.Load(id, Limit);
            Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(WaitForSignal.BookmarkName, null, Limit));
        }
        else app.Run(Limit);
        // The spans of a part leave before its host reports the unload.
        await unloaded.Task.WaitAsync(Limit);
        return app.Id;
    }
}

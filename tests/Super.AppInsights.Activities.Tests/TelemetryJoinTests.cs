using System.Activities.Statements;
using System.Text.Json;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class TelemetryJoinTests
{
    [Fact]
    public async Task SyntheticJobExportJoinsOnTheJobGuidOnly()
    {
        var jobId = Guid.Parse("813bc423-dc95-4196-9094-f0dca4d57a4e");
        var trace = await Trace(jobId);
        // A queue item's Key identifies the item. ExecutorJobId is numeric, even for the same job.
        using var export = JsonDocument.Parse("""
            [
              {"EventType":"queueItem.transactionCompleted","Key":"813bc423-dc95-4196-9094-f0dca4d57a4e","ExecutorJobId":42},
              {"EventType":"job.completed","Key":"47c1f5a2-87da-47ba-be63-59b2b957c913","ProcessName":"Other"},
              {"EventType":"job.completed","Key":"813BC423-DC95-4196-9094-F0DCA4D57A4E","ProcessName":"Orders"}
            ]
            """);

        var job = Assert.Single(Matches(export, trace));
        Assert.Equal("Orders", job.GetProperty("ProcessName").GetString());
        Assert.Equal("813bc423-dc95-4196-9094-f0dca4d57a4e", trace[TelemetryConventions.JobKey]);
        Assert.Equal("813bc423dc9541969094f0dca4d57a4e", trace[TelemetryConventions.TraceId]);
    }

    [Fact]
    public async Task FallbackTraceCannotSupplyAMissingJobKey()
    {
        var trace = await Trace(Guid.Empty);
        // Force a lookalike key so using the random trace ID as a fallback join would fail this test.
        var lookalike = Guid.ParseExact(trace[TelemetryConventions.TraceId], "N");
        using var export = JsonDocument.Parse($$"""
            [{"EventType":"job.completed","Key":"{{lookalike:D}}"}]
            """);

        Assert.DoesNotContain(TelemetryConventions.JobKey, trace.Keys);
        Assert.Empty(Matches(export, trace));
    }

    // Read the real Azure Monitor JSON on loopback. The job and Data Export rows are synthetic.
    private static async Task<Dictionary<string, string>> Trace(Guid jobId)
    {
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new TrackEvent { EventName = "OrderPlaced" } }
        };
        var events = await StandaloneTrackEventTests.InvokeWithResponse(root, false, [], versioned: true, jobId);
        Assert.Equal(3, events.Length);
        var dimensions = events.Select(item => item.GetProperty("properties").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!)).ToList();
        var trace = Assert.Single(dimensions.Select(d => d[TelemetryConventions.TraceId]).Distinct());
        Assert.NotEqual(Guid.Empty, Guid.ParseExact(trace, "N"));
        Assert.All(dimensions, d =>
        {
            TelemetryConventionTests.AssertDeclared(d.Keys);
            Assert.Equal(TelemetrySchema.Version, d[TelemetryConventions.SchemaVersion]);
            Assert.Equal(jobId != Guid.Empty, d.ContainsKey(TelemetryConventions.JobKey));
            if (jobId != Guid.Empty) Assert.Equal(jobId.ToString("D"), d[TelemetryConventions.JobKey]);
        });
        return dimensions[0];
    }

    private static IEnumerable<JsonElement> Matches(JsonDocument export, Dictionary<string, string> trace)
    {
        if (!trace.TryGetValue(TelemetryConventions.JobKey, out var key)) return [];
        var id = Guid.ParseExact(key, "D");
        return export.RootElement.EnumerateArray().Where(row =>
            row.GetProperty("EventType").GetString()?.StartsWith("job.", StringComparison.Ordinal) == true &&
            row.GetProperty("Key").GetGuid() == id);
    }
}

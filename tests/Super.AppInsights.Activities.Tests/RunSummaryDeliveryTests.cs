using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class RunSummaryDeliveryTests
{
    [Theory]
    [InlineData("""{"successPercent":100,"exclude":[]}""", 5)]
    [InlineData("""{"exclude":["*"]}""", 0)]
    public void OneSummaryArrivesWithTheSameCountsWhateverThePolicySelects(string policy, int events)
    {
        // The identities look like card numbers and must still survive every filter.
        var jobId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-000000000000");
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { EventName = "Step" }, sink);
        var settings = new Settings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = policy });
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new WriteMessage { DisplayName = "First" }, new WriteMessage { DisplayName = "Second" }, new WriteMessage { DisplayName = "Third" } }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [new RunSummaryExtension(), client], projectSettings: settings);
        invoker.Extensions.Add(TestRobot.Create(AppContext.BaseDirectory, settings, jobId));
        invoker.Invoke(WorkflowTestHost.Timeout);

        // The summary is the last event of the run.
        Assert.Equal(TelemetrySchema.Prefix + "job.summary", sink.Sent[^1].Name);
        Assert.Equal(events, sink.Sent.Count(item => item.Name == "Step"));
        Assert.Equal(events + 1, sink.Sent.Count);
        using var json = JsonDocument.Parse(sink.Sent[^1].Properties["Record"]);
        var summary = json.RootElement;
        Assert.Equal(jobId, summary.GetProperty("jobId").GetGuid());
        Assert.Equal(sink.Sent[^1].Properties[TelemetryConventions.WorkflowInstanceId], summary.GetProperty("workflowInstanceId").GetString());
        Assert.True(summary.GetProperty("activities").GetProperty("closed").GetInt32() >= 5);
        Assert.Equal(4, summary.GetProperty("slowest").GetArrayLength());
        var delivery = Assert.Single(summary.GetProperty("health").GetProperty("sinks").EnumerateArray());
        Assert.Equal((events, events, 0), (delivery.GetProperty("accepted").GetInt32(), delivery.GetProperty("exported").GetInt32(),
            delivery.GetProperty("pending").GetInt32()));
    }
}

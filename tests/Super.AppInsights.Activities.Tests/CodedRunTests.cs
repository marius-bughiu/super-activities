using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class CodedRunTests
{
    [Fact]
    public void StepsAndTrackedEventsReachApplicationInsights()
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var run = CodedRun.Begin("Main.cs", extensions: [client], projectSettings: new Settings(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}"""
        }));
        SuperCode.Step("Read the invoice", () => { });
        Assert.True(SuperCode.Track("InvoicePosted", new Dictionary<string, object?> { ["Total"] = 12.5m, ["Token"] = "hidden-value" }));
        run.Complete();

        var steps = sink.Sent.Where(item => item.Name == "Activity").ToDictionary(item => item.Properties["ActivityName"]);
        Assert.Equal(["Main.cs", "Read the invoice"], steps.Keys.Order());
        Assert.Equal("Closed", steps["Read the invoice"].Properties["State"]);
        Assert.Contains("DurationMs", steps["Read the invoice"].Properties.Keys);
        var tracked = Assert.Single(sink.Sent, item => item.Name == "InvoicePosted").Properties;
        Assert.Equal("12.5", tracked["Total"]);
        Assert.DoesNotContain("hidden-value", string.Join(' ', tracked.Values));
        Assert.Equal(run.WorkflowInstanceId.ToString("D"), tracked[TelemetryConventions.WorkflowInstanceId]);
    }
}

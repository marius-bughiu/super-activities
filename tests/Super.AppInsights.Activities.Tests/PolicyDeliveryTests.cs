using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Audit.Activities;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.TestFixtures;
using Xunit;
using static Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Everything that Super sends to Application Insights names the operator's policy.</summary>
public sealed class PolicyDeliveryTests : IDisposable
{
    private readonly PolicyFixture _fixture = new();

    public PolicyDeliveryTests()
    {
        _fixture.Publish(new Dictionary<string, object> { ["Super.Extensions.CaptureOutputArguments"] = false }, version: 17);
        _fixture.UseMachine();
    }

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(false, """{"id":"a"}""")]
    [InlineData(true, """{"id":"a"}""")]
    // The fields of the policy are no data of the workflow, so an allow-list need not name them.
    [InlineData(true, """{"id":"a","allowListOnly":true}""")]
    public void EveryEventAndRecordNamesThePolicyInBothFormats(bool versioned, string redaction)
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { EventName = "Step", UseVersionedDimensions = versioned }, sink);
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""",
            [SuperExtensionsSettingKeys.RedactionPolicy] = redaction
        });
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new WriteMessage { DisplayName = "First" }, new TrackEvent { EventName = "Own" }, new GetJobProvenance() }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root,
            [new JobProvenanceExtension(), new RunSummaryExtension(), client], projectSettings: settings);
        invoker.Extensions.Add(TestRobot.Create(AppContext.BaseDirectory, settings, Guid.NewGuid()));
        invoker.Invoke(WorkflowTestHost.Timeout);

        string[] names = [.. sink.Sent.Select(item => item.Name)];
        Assert.All(new[] { "Step", "Own", TelemetrySchema.Prefix + "job.provenance", TelemetrySchema.Prefix + "job.summary" }, name => Assert.Contains(name, names));
        Assert.All(sink.Sent, item =>
        {
            Assert.Equal(("central", "17"), (item.Properties.GetValueOrDefault(PolicyId), item.Properties.GetValueOrDefault(PolicyVersion)));
            Assert.Equal(64, item.Properties[PolicySha256].Length);
        });
        using var provenance = JsonDocument.Parse(sink.Sent.First(item => item.Name == TelemetrySchema.Prefix + "job.provenance").Properties["Record"]);
        var stamp = provenance.RootElement.GetProperty("data").GetProperty("job").GetProperty("policy");
        Assert.Equal(("central", 17), (stamp.GetProperty("id").GetString(), stamp.GetProperty("version").GetInt32()));
        Assert.Equal(sink.Sent[0].Properties[PolicySha256], stamp.GetProperty("sha256").GetString());
    }

    // The SDK obeys its own switch, so Super cannot keep App Insights on. It must say so.
    [Theory]
    [InlineData("true", "connection", true)]
    [InlineData(null, "connection", false)]
    [InlineData(null, null, true)]
    public void AnAppInsightsThatIsOffAgainstThePolicyIsAGap(string? disabled, string? connection, bool gap)
    {
        _fixture.Publish(new Dictionary<string, object> { ["Super.AppInsights.Enabled"] = true }, version: 18);
        Environment.SetEnvironmentVariable("OTEL_SDK_DISABLED", disabled);
        try
        {
            using var client = new AppInsightsActivityExtension(new AppInsightsSettings
            {
                InstrumentationKey = connection == null ? null : "InstrumentationKey=00000000-0000-0000-0000-000000000001;IngestionEndpoint=https://localhost:9/"
            });
            var root = new Sequence { Activities = { new SuperInitialize() } };
            var robot = TestRobot.Create(AppContext.BaseDirectory, new Settings(new()), Guid.NewGuid());
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [client], projectSettings: new Settings(new()));
            invoker.Extensions.Add(robot);
            invoker.Invoke(WorkflowTestHost.Timeout);
            Assert.Equal(gap, ((TestRobot)robot).Log.Any(line => line.Message.Contains("AppInsightsActivityExtension (extension_inactive)")));
        }
        finally { Environment.SetEnvironmentVariable("OTEL_SDK_DISABLED", null); }
    }
}

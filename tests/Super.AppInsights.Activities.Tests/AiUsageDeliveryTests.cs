using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Audit.Activities;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.Governance.Activities;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities.Tests;

public sealed class AiUsageDeliveryTests
{
    // No code in the sink knows about AI usage. The counts arrive even if the volume policy sends no activity.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheUsageOfAJobIsInItsRequestAndInItsEvents(bool summary)
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink($"InstrumentationKey={Guid.NewGuid()}", null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"exclude":["*"]}"""
        });
        WriteAiAuditRecord Call() => new() { Outcome = AiCallOutcome.Completed, Provider = "example", Model = "demo-model", InputTokens = new(400L), OutputTokens = new(50L) };
        var root = new Sequence { DisplayName = "Main", Activities = { new SuperInitialize(), Call(), Call() } };
        // The counter reads its settings when it is created. Discovery does that with the settings of the run.
        Environment.SetEnvironmentVariable("SUPER_GOVERNANCE_AI_BUDGET", """{"job":{"calls":1}}""");
        AiUsageExtension usage;
        try { usage = new(); }
        finally { Environment.SetEnvironmentVariable("SUPER_GOVERNANCE_AI_BUDGET", null); }
        IActivityExtension[] extensions = [extension, usage, .. summary ? [new RunSummaryExtension()] : Array.Empty<IActivityExtension>()];
        new WorkflowInvoker(root).UseSuperExtensions(root, extensions, projectSettings: settings).Invoke(WorkflowTestHost.Timeout);

        var request = Received.Parse(receiver.Single("RequestData").GetRawText());
        Assert.Equal(("2", "800", "100"), (request[Names.RunAiCalls], request[Names.RunAiInputTokens], request[Names.RunAiOutputTokens]));
        Assert.Equal("true", request[Names.RunAiBudgetUsedUp], ignoreCase: true);
        var events = receiver.All("EventData").Select(item => Received.Parse(item.GetRawText())).ToLookup(item => item.Name);
        long Calls(string name) => JsonDocument.Parse(events[TelemetrySchema.Prefix + name].Last()["Record"]!).RootElement
            .GetProperty("ai").GetProperty("calls").GetInt64();
        Assert.Equal(2, Calls("ai.usage"));
        if (summary) Assert.Equal(2, Calls("job.summary"));
        Assert.Contains(events[SecurityRecord.Name], item => item["Record"]!.Contains("\"job.calls\""));
    }
}

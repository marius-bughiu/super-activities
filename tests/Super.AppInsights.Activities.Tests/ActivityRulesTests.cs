using System.Activities;
using System.Activities.Statements;
using Super.Diagnostics.Activities;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ActivityRulesTests
{
    [Fact]
    public void FirstMatchingRuleLimitsArgumentsAndFlushesWhenRootIsHidden()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });
        var flushes = new List<int>();
        host.Sink.OnFlush = () => flushes.Add(host.Sink.Sent.Count);
        var settings = Rules("""
            [
              {"displayName":"Order *","level":"Span+Arguments","arguments":["When","Password"],"milestone":"Accepted"},
              {"type":"System.Activities.Statements.Sequence","level":"Off"},
              {"displayName":"*","level":"Summary"}
            ]
            """);

        host.Run(SafeTelemetryTests.SecretsProbe.Create("Order 42"), projectSettings: settings);

        var properties = Assert.Single(host.Sink.Sent).Properties;
        Assert.Equal("Order 42", properties["ActivityName"]);
        Assert.Equal("Accepted", properties["Milestone"]);
        Assert.Equal("2026-12-16T10:30:00.0000000Z", properties["Arg.When"]);
        Assert.Equal("Arg.When", Assert.Single(properties.Keys, key => key.StartsWith("Arg.", StringComparison.Ordinal)));
        Assert.Equal(1, Assert.Single(flushes));
    }

    [Fact]
    public void SpanOmitsArgumentsAndUsesTheRunsMilestoneLimits()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });
        const string rules = """
            [
              {"displayName":"Submit","level":"Span","milestone":"Order accepted"},
              {"displayName":"*","level":"Off"}
            ]
            """;

        host.Run(new WriteMessage { DisplayName = "Submit", Message = "ok" }, projectSettings: Rules(rules, maxLength: 5));
        host.Run(new WriteMessage { DisplayName = "Submit", Message = "ok" }, projectSettings: Rules(rules, sensitiveNames: "milestone"));

        Assert.Collection(host.Sink.Sent,
            item => Assert.Equal("Order...[truncated, 14 chars]", item.Properties["Milestone"]),
            item => Assert.False(item.Properties.ContainsKey("Milestone")));
        Assert.All(host.Sink.Sent, item => Assert.False(item.Properties.ContainsKey("Arg.Message")));
    }

    [Fact]
    public void ASetCaptureLevelScopeSelectsEventsAndArgumentsForItsBody()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { CaptureArguments = true });
        static SetCaptureLevel Scope(ActivityTelemetryLevel level, string name) => new()
        {
            Level = level,
            Body = new ActivityAction { Handler = new WriteMessage { DisplayName = name, Message = "ok" } }
        };
        host.Run(new Sequence
        {
            Activities =
            {
                new WriteMessage { DisplayName = "Before", Message = "ok" }, Scope(ActivityTelemetryLevel.Off, "Hidden"),
                Scope(ActivityTelemetryLevel.Span, "Plain"), Scope(ActivityTelemetryLevel.SpanWithArguments, "Detailed"),
                new WriteMessage { DisplayName = "After", Message = "ok" }
            }
        }, projectSettings: new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100}"""
        }));

        var writes = host.Sink.Sent.Where(item => item.Properties["ActivityType"].EndsWith("WriteMessage")).ToArray();
        Assert.Equal(["Before", "Plain", "Detailed", "After"], writes.Select(item => item.Properties["ActivityName"]));
        Assert.Equal([true, false, true, true], writes.Select(item => item.Properties.ContainsKey("Arg.Message")));
    }

    [Fact]
    public void RulesCannotEnableArgumentCaptureOnAClientThatDisabledIt()
    {
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { CaptureArguments = false }, sink);
        var root = new WriteMessage { DisplayName = "Submit", Message = "ok" };
        var settings = Rules("""
            [
              {"displayName":"Submit","level":"Span+Arguments","arguments":["Message"]},
              {"displayName":"*","level":"Off"}
            ]
            """);

        new WorkflowInvoker(root).UseSuperExtensions(root, [client], captureArguments: true, projectSettings: settings).Invoke();

        Assert.False(Assert.Single(sink.Sent).Properties.ContainsKey("Arg.Message"));
    }

    [Fact]
    public void ErrorsEmitsOnlyFaultedActivities()
    {
        using var host = new TelemetryHost();
        var workflow = new TryCatch
        {
            Try = new Throw
            {
                DisplayName = "Reject order",
                Exception = new InArgument<Exception>(_ => new InvalidOperationException())
            },
            Catches = { new Catch<InvalidOperationException>
            {
                Action = new ActivityAction<InvalidOperationException> { Handler = new Sequence() }
            } }
        };

        host.Run(workflow, projectSettings: Rules("""[{"displayName":"*","level":"Errors"}]"""));

        var properties = Assert.Single(host.Sink.Sent).Properties;
        Assert.Equal("Reject order", properties["ActivityName"]);
        Assert.Equal("Faulted", properties["State"]);
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("Summary")]
    [InlineData("UnknownLevel")] // Malformed rules also suppress automatic telemetry.
    public void SuppressingAutomaticEventsKeepsExplicitEvents(string level)
    {
        using var host = new TelemetryHost();
        var settings = Rules($$"""[{"displayName":"*","level":"{{level}}"}]""");

        host.Run(new TrackEvent { EventName = "Order accepted" }, projectSettings: settings);

        Assert.Equal("Order accepted", Assert.Single(host.Sink.Sent).Name);
    }

    private static Settings Rules(string text, int maxLength = ValueRedaction.DefaultMaxLength, string sensitiveNames = "") =>
        new(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.ActivityRules] = text,
            [SuperExtensionsSettingKeys.MaxValueLength] = maxLength,
            [SuperExtensionsSettingKeys.SensitiveNames] = sensitiveNames
        });
}

using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.Extensions;
using Super.TestFixtures;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities.Tests;

public sealed class TelemetryConventionTests
{
    private static readonly string[] Attributes = typeof(Names).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (string)field.GetRawConstantValue()!).ToArray();

    [Fact]
    public void SchemaLocationAndDocumentCoverEveryDeclaredName()
    {
        const string prefix = "io.github.marius_bughiu.super.";
        Assert.Equal(prefix, TelemetrySchema.Prefix);
        Assert.Equal("https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/telemetry/schemas/" +
            TelemetrySchema.Version, TelemetrySchema.Url);
        var folder = Path.Combine(AppContext.BaseDirectory, "telemetry");
        var schema = File.ReadAllLines(Path.Combine(folder, "schemas", TelemetrySchema.Version));
        Assert.Contains("schema_url: " + TelemetrySchema.Url, schema);
        Assert.Contains("  " + TelemetrySchema.Version + ":", schema);
        var document = File.ReadAllText(Path.Combine(folder, TelemetrySchema.Version + ".md"));
        Assert.Contains(TelemetrySchema.Url, document);
        Assert.Contains(prefix, document);

        string[] standards = ["service.name", "service.version", "service.instance.id", "host.name",
            "exception.type", "exception.message", "error.type", "messaging.system.name", "messaging.operation.name",
            "messaging.operation.type", "messaging.destination.name", "messaging.message.id"];
        Assert.Distinct(Attributes);
        foreach (var name in Attributes)
        {
            var label = name;
            if (!standards.Contains(name))
            {
                Assert.StartsWith(prefix, name);
                label = name[prefix.Length..];
                Assert.Matches(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*\.?$", label);
            }
            Assert.Contains($"| `{label}` |", document);
        }
    }

    [Theory]
    [InlineData(true, 1, null)]
    [InlineData(true, 2, "2")]
    [InlineData(false, 2, null)]
    public void OnlyAVersionedEventOfAResumedPartNamesItsSegment(bool versioned, int segment, string? expected)
    {
        var id = Guid.NewGuid();
        var source = new RunMetadata();
        if (segment > 1) source.Trace.Resume(new(segment - 1, new(id.ToString("N"), "b7ad6b7169203331", 1), null));
        var properties = new Dictionary<string, string>();
        new AppInsightsDimensions(versioned).AddIdentity(properties, id, new RunContext(id, source, ValueRedaction.Default), automatic: true);
        Assert.Equal(expected, properties.GetValueOrDefault(Names.RunSegment));
        AssertDeclared(properties.Keys.Where(key => key.StartsWith(TelemetrySchema.Prefix, StringComparison.Ordinal)));
    }

    internal static void AssertDeclared(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (key.StartsWith(Names.PropertyPrefix, StringComparison.Ordinal) ||
                key.StartsWith(Names.ArgumentPrefix, StringComparison.Ordinal)) continue;
            Assert.Contains(key, Attributes);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackagedSchemaTableMatchesActualEventFields(bool versioned)
    {
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize(),
                new TrackEvent { EventName = "Order", EventProperties = { ["Count"] = new InArgument<int>(1) } }
            }
        };
        var events = await StandaloneTrackEventTests.InvokeWithResponse(root, false, [], versioned, Guid.NewGuid());
        var keys = events.SelectMany(e => e.GetProperty("properties").EnumerateObject().Select(p => p.Name)).ToHashSet();

        using var host = new TelemetryHost(new AppInsightsSettings { UseVersionedDimensions = versioned, CaptureArguments = true });
        var settings = new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """
                [{"displayName":"Submit","level":"Span+Arguments","arguments":["When"],"milestone":"Ready"}]
                """
        });
        host.Run(SafeTelemetryTests.SecretsProbe.Create("Submit"), projectSettings: settings);
        keys.UnionWith(host.Sink.Sent.SelectMany(item => item.Properties.Keys));

        // Expand the two variable suffixes with the argument and user property in this fixture.
        var document = Path.Combine(AppContext.BaseDirectory, "telemetry-schema.md");
        var fields = File.ReadLines(document).SkipWhile(line => !line.StartsWith("| Default key |", StringComparison.Ordinal))
            .TakeWhile(line => line.StartsWith("| ", StringComparison.Ordinal))
            .Skip(2).Select(row => row.Split('|')[versioned ? 2 : 1].Trim()).Where(cell => cell != "—")
            .Select(cell => cell.Replace("`", "").Replace(" + name", "When").Replace(" + key", "Count")
                .Replace("Caller key", "Count"))
            .Select(key => versioned ? TelemetrySchema.Prefix + key : key);
        Assert.Equal(keys.Order(), fields.Order());

        // The security review pack promises reviewers the same fields. Count is a name from the author.
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "security-page.md"));
        Assert.All(keys.Where(key => key != "Count"), key => Assert.Contains("`" + key
            .Replace(TelemetrySchema.Prefix, "").Replace("When", "<name>").Replace("Count", "<name>") + "`", page));
    }

    [Fact]
    public void ArgumentsAndMilestoneAreRedactedBeforeRenaming()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { UseVersionedDimensions = true, CaptureArguments = true });
        var settings = new Settings(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """
                [
                  {"displayName":"Submit","level":"Span+Arguments","arguments":["When","Password"],"milestone":"Ready"},
                  {"displayName":"*","level":"Off"}
                ]
                """
        });
        host.Run(SafeTelemetryTests.SecretsProbe.Create("Submit"), projectSettings: settings);
        var fields = Assert.Single(host.Sink.Sent).Properties;
        AssertDeclared(fields.Keys);
        Assert.Equal("Ready", fields[Names.Milestone]);
        Assert.Equal("Submit", fields[Names.ActivityDisplayName]);
        Assert.Equal("SecretsProbe", fields[Names.ActivityType]);
        Assert.Equal(typeof(SafeTelemetryTests.SecretsProbe).FullName, fields[Names.ActivityClrType]);
        Assert.Equal("2026-12-16T10:30:00.0000000Z", fields[Names.ArgumentPrefix + "When"]);
        Assert.Single(fields.Keys, name => name.StartsWith(Names.ArgumentPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain(Names.JobKey, fields.Keys);
        Assert.Contains(Names.ActivityDurationMs, fields.Keys);
    }

    [Fact]
    public void GenericActivityHasAShortNameWithoutNamespacesOrTypeArguments()
    {
        using var host = new TelemetryHost(new AppInsightsSettings { UseVersionedDimensions = true });
        host.Run(new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1 }),
            Body = new ActivityAction<int> { Handler = new WriteMessage { Message = "Hello" } }
        });
        Assert.All(host.Sink.Sent, item => AssertDeclared(item.Properties.Keys));
        var loop = Assert.Single(host.Sink.Sent, item => item.Properties[Names.ActivityType] == "ForEach");
        Assert.Equal(typeof(ForEach<int>).FullName, loop.Properties[Names.ActivityClrType]);
        Assert.Equal("Closed", loop.Properties[Names.ActivityState]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StandalonePropertiesCannotClaimAJobOrUiPathIdentity(bool versioned)
    {
        var root = new TrackEvent
        {
            EventName = "OrderPlaced",
            EventProperties =
            {
                ["UiPath.fake"] = new InArgument<string>("user"),
                [Names.JobKey] = new InArgument<string>("fake-job"),
                [Names.SchemaVersion] = new InArgument<string>("fake-schema"),
                ["Password"] = new InArgument<string>("never"),
                ["Count"] = new InArgument<int>(4)
            }
        };
        var item = Assert.Single(await StandaloneTrackEventTests.InvokeWithResponse(root, false, [], versioned));
        var fields = item.GetProperty("properties");
        Assert.NotEqual(Guid.Empty, fields.GetProperty(versioned ? Names.WorkflowInstanceId : "WorkflowInstanceId").GetGuid());
        Assert.False(fields.TryGetProperty(Names.TraceId, out _));
        Assert.False(fields.TryGetProperty(Names.JobKey, out _));
        Assert.False(fields.TryGetProperty("UiPath.fake", out _));
        Assert.Equal("user", fields.GetProperty(Names.PropertyPrefix + "UiPath.fake").GetString());
        // The default sensitive-name policy drops a user-supplied "key" before projection.
        Assert.DoesNotContain("fake-job", item.GetRawText());
        Assert.Equal("fake-schema", fields.GetProperty(Names.PropertyPrefix + Names.SchemaVersion).GetString());
        Assert.DoesNotContain("never", item.GetRawText());
        if (versioned)
        {
            AssertDeclared(fields.EnumerateObject().Select(property => property.Name));
            Assert.Equal(TelemetrySchema.Version, fields.GetProperty(Names.SchemaVersion).GetString());
            Assert.Equal("4", fields.GetProperty(Names.PropertyPrefix + "Count").GetString());
        }
        else
        {
            Assert.False(fields.TryGetProperty(Names.SchemaVersion, out _));
            Assert.Equal("4", fields.GetProperty("Count").GetString());
        }
    }

    [Fact]
    public void DirectEventsKeepCallerPropertiesSeparateAndHaveNoImplicitContext()
    {
        using var sink = new RecordingSink();
        using var extension = AppInsights.Create(new AppInsightsSettings { UseVersionedDimensions = true }, sink);
        extension.TrackCustomEvent("One", null);
        extension.TrackCustomEvent("Two", new Dictionary<string, object> { ["region"] = "EU" });
        extension.Flush();
        Assert.All(sink.Sent, e =>
        {
            AssertDeclared(e.Properties.Keys);
            Assert.Equal(TelemetrySchema.Version, e.Properties[Names.SchemaVersion]);
            Assert.DoesNotContain(Names.WorkflowInstanceId, e.Properties.Keys);
        });
        Assert.Single(sink.Sent[0].Properties);
        Assert.Equal("EU", sink.Sent[1].Properties[Names.PropertyPrefix + "region"]);
    }
}

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Json.Activities;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

public sealed class SecuritySchemaTests
{
    private const string Chain = TelemetrySchema.Prefix + "audit.chain.";

    private static JsonObject Example(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "examples", name + ".json")))!.AsObject();

    private static bool IsValid(JsonObject record) => !JsonSchemaValidator.Validate(record.ToJsonString(), Schema).Any();

    private static void Rejects(JsonObject example, string name, JsonNode? value)
    {
        var record = example.DeepClone().AsObject();
        record[name] = value;
        Assert.False(IsValid(record), name + " = " + value?.ToJsonString());
    }

    private static void Accepts(JsonObject example, string name, JsonNode? value)
    {
        var record = example.DeepClone().AsObject();
        record[name] = value;
        Assert.True(IsValid(record), name + " = " + value?.ToJsonString());
    }

    [Theory]
    [InlineData("run", "run.started")]
    [InlineData("activity", "credential.read")]
    [InlineData("chain", "http.request")]
    [InlineData("ai", "ai.call")]
    [InlineData("budget", "ai.budget")]
    [InlineData("usage", "ai.usage")]
    [InlineData("agent", "agent.command")]
    [InlineData("orchestrator", "orchestrator.audit")]
    [InlineData("job", "job.faulted")]
    [InlineData("evidence", "evidence.attached")]
    public void EveryProducerSharesOneEnvelope(string name, string kind)
    {
        var example = Example(name);
        Assert.Equal(kind, Validate(example.ToJsonString()).Kind());
        foreach (var field in JsonNode.Parse(Schema)!["required"]!.AsArray())
        {
            var record = example.DeepClone().AsObject();
            Assert.True(record.Remove(field!.GetValue<string>()));
            Assert.False(IsValid(record), field.GetValue<string>());
        }
    }

    [Fact]
    public void OnlyRunsAndActivitiesNeedAWorkflow()
    {
        var run = Example("run");
        var step = Example("activity");
        Assert.True(step.Remove(ActivityId));
        foreach (var record in new[] { run, step, Example("activity"), Example("chain") })
        {
            Assert.True(IsValid(record));
            foreach (var field in new[] { WorkflowInstanceId, TraceId })
            {
                var partial = record.DeepClone().AsObject();
                Assert.True(partial.Remove(field));
                Assert.False(IsValid(partial), $"{partial[SecurityRecord.Name]} without {field}");
            }
        }
        // Audit entries and job events read from Orchestrator can use the same event names without a workflow.
        foreach (var name in new[] { "agent", "orchestrator", "job" })
        {
            var record = Example(name);
            Assert.False(record.ContainsKey(WorkflowInstanceId) || record.ContainsKey(TraceId));
            foreach (var kind in new[] { "job.faulted", "asset.read" }) Accepts(record, SecurityRecord.Name, kind);
            Rejects(record, SecurityRecord.Name, "run.faulted");
            Rejects(record, WorkflowInstanceId, "e026fb18-329e-4551-83f9-95934f74e1d7");
            Rejects(record, ActivityInstanceId, "8");
        }
    }

    [Fact]
    public void TheAuditFieldsAreDocumentedAndTheExampleUsesEachChainField()
    {
        var audit = JsonNode.Parse(Schema)!["properties"]!.AsObject().Select(field => field.Key).Where(name => name.Contains(".audit.")).ToArray();
        string guide = File.ReadAllText(Path.Combine(Root, SecurityRecord.Version + ".md"));
        var example = Example("chain");
        Assert.Equal(4, audit.Count(field => field.StartsWith(Chain)));
        Assert.All(audit, field =>
        {
            Assert.Equal(field.StartsWith(Chain), example.ContainsKey(field));
            Assert.Contains($"`{field.Replace(TelemetrySchema.Prefix, "")}`", guide);
        });
    }

    [Fact]
    public void AnAiRecordSaysHowTheCallEndedAndCanJoinAChain()
    {
        const string ai = SecurityRecord.Ai;
        var record = Example("ai");
        var chained = record.DeepClone().AsObject();
        foreach (var (name, value) in Example("chain").Where(field => field.Key.StartsWith(Chain))) chained[name] = value!.DeepClone();
        Assert.True(IsValid(chained));

        Rejects(record, ai + "outcome", "Closed");
        // The hash of a short text without a key can be guessed. The form tells the two apart.
        Rejects(record, ai + "input_hash", new string('a', 64));
        Rejects(record, ai + "output_hash", "[redacted]");
        Rejects(record, ai + "hash_state", "plain");
        Rejects(record, ai + "input_preview", new string('a', 257));
        foreach (var message in new[] { "Bad request", "顧客を要約できません", "{\"error\":\"x\"}", "https://example.org/x", new string('a', 257) })
            Rejects(record, ai + "error_type", message);
        Accepts(record, ai + "error_type", "Sample.Client+Error`1");
        Rejects(record, ai + "cost_amount", -1);
        Rejects(record, "gen_ai.usage.input_tokens", 1.5);
        Rejects(record, ai + "decision_time", "yesterday");
        foreach (var field in new[] { ai + "outcome", ai + "hash_state", ai + "cost_amount", ActivityId })
        {
            var partial = record.DeepClone().AsObject();
            Assert.True(partial.Remove(field));
            Assert.False(IsValid(partial), field);
        }
        // The observer outside a call knows less about it.
        Accepts(Example("activity"), SecurityRecord.Name, "ai.invoke");
    }

    [Fact]
    public void AUsageRecordHasNumbersOnly()
    {
        var record = Example("usage");
        foreach (var name in new[] { RunAiCalls, RunAiDurationMs, RunAiInputTokens, RunAiUnitsPrefix + "aiu", RunAiCostPrefix + "usd" })
        {
            Rejects(record, name, "1");
            Rejects(record, name, -1);
        }
        foreach (var name in new[] { RunAiCalls, WorkflowInstanceId })
        {
            var partial = record.DeepClone().AsObject();
            Assert.True(partial.Remove(name));
            Assert.False(IsValid(partial), name);
        }
        Accepts(record, RunAiUnitsPrefix + "agu", 0.5);
    }

    [Fact]
    public void AChainStartsWithoutAPreviousRecordAndNeedsBothItsIdAndPosition()
    {
        var record = Example("chain");
        Rejects(record, Chain + "sequence", -1);
        Rejects(record, Chain + "previous_sha256", "short");
        Assert.True(record.Remove(Chain + "checkpoint"));
        Assert.True(record.Remove(Chain + "previous_sha256"));
        Assert.True(IsValid(record));
        foreach (var field in new[] { "id", "sequence" })
        {
            var partial = record.DeepClone().AsObject();
            Assert.True(partial.Remove(Chain + field));
            Assert.False(IsValid(partial), field);
        }
    }

    [Fact]
    public void AnExecutorHasBothFormsOfItsCreationTimeOrNeither()
    {
        foreach (var name in new[] { "run", "activity", "chain", "ai" })
        {
            var example = Example(name);
            Assert.Equal(DateTime.FromFileTimeUtc(long.Parse(example[SecurityRecord.ExecutorFileTime]!.GetValue<string>())).ToString("O"),
                example[SecurityRecord.ExecutorCreated]!.GetValue<string>());
        }
        var record = Example("run");
        Rejects(record, SecurityRecord.ExecutorPid, 0);
        Rejects(record, SecurityRecord.ExecutorPid, "4120");
        Rejects(record, SecurityRecord.ExecutorCreated, "2026-03-19T10:15:02.3512876+01:00");
        // Many readers round a JSON number of this size.
        Rejects(record, SecurityRecord.ExecutorFileTime, 134183889023512876);
        Rejects(record, SecurityRecord.OmittedFields, 0);
        foreach (var field in new[] { SecurityRecord.ExecutorPid, SecurityRecord.ExecutorCreated, SecurityRecord.ExecutorFileTime })
        {
            var partial = record.DeepClone().AsObject();
            Assert.True(partial.Remove(field));
            Assert.False(IsValid(partial), field);
        }
        Assert.True(record.Remove(SecurityRecord.ExecutorCreated) & record.Remove(SecurityRecord.ExecutorFileTime));
        Assert.True(IsValid(record));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.1.0")]
    public void ANewVersionOnlyAddsOptionalFields(string version)
    {
        var (first, current) = (JsonNode.Parse(File.ReadAllText(Path.Combine(Root, version + ".schema.json")))!, JsonNode.Parse(Schema)!);
        // A description can change when an issue starts to write a reserved field.
        static string? Rules(JsonNode? field)
        {
            var rules = field?.DeepClone().AsObject();
            rules?.Remove("description");
            return rules?.ToJsonString();
        }
        Assert.Equal(first["required"]!.ToJsonString(), current["required"]!.ToJsonString());
        Assert.All(first["properties"]!.AsObject().Where(field => field.Key != SecurityRecord.Name), field =>
            Assert.Equal(Rules(field.Value), Rules(current["properties"]![field.Key])));
        // The guide of an earlier version names everything that came later.
        var added = current["properties"]!.AsObject().Select(field => field.Key).Except(first["properties"]!.AsObject().Select(field => field.Key));
        string guide = File.ReadAllText(Path.Combine(Root, version + ".md"));
        Assert.Equal(added.Order(), Regex.Matches(guide, "^- `(.+)`", RegexOptions.Multiline).Select(name => name.Groups[1].Value).Order());
    }

    // Records of a later 1.x version must stay valid for a collector that knows only an earlier one.
    [Fact]
    public void MinorVersionsCanAddFieldsAndEventsButAMajorVersionCannotPass()
    {
        const string prefix = TelemetrySchema.Prefix;
        var record = Example("activity");
        Accepts(record, Security + "version", "1.4.2");
        // The shared conventions have a version of their own.
        Accepts(record, SchemaVersion, "2.0.0");
        Accepts(record, Security + "event", "secret.leak_prevented");
        Accepts(record, Security + "category_uid", 2);
        Accepts(record, prefix + "network.port", 443);
        Accepts(record, prefix + "transaction.key", "0b1de3f0-5c0e-4f2c-9a63-2f6f0b6f7a11");
        Accepts(record, "gen_ai.operation.name", "execute_tool");
        Accepts(record, "mcp.method.name", "tools/call");

        Rejects(record, Security + "version", "2.0.0");
        Rejects(record, SchemaVersion, "2.0");
        Rejects(record, Security + "event", "Not An Event");
        Rejects(record, Security + "outcome", "Succeeded");
        Rejects(record, Security + "category_uid", "3");
        Rejects(record, "exception.message", "private");
        Rejects(record, "message", "private");
        // Keep the object flat. Log stores index one column per name.
        Rejects(record, prefix + "network.details", new JsonObject());
        Rejects(record, prefix + "network.tags", new JsonArray("a"));
        Rejects(record, prefix + "network.name", null);
        Rejects(record, prefix + "network..port", 1);
        Rejects(record, prefix + "network.text", new string('a', 4097));
        Rejects(record, prefix + new string('a', 60) + "." + new string('b', 60), 1);
    }

    [Theory]
    [InlineData("AssetName", true)]
    [InlineData("a", true)]
    [InlineData("Folder_Path-2", true)]
    [InlineData("", false)]
    [InlineData("2nd", false)]
    [InlineData("A.B", false)]
    [InlineData("region.code", false)]
    [InlineData("A B", false)]
    [InlineData("Name\n", false)]
    [InlineData("Größe", false)]
    public void CodeAndSchemaAgreeOnTheNamesOfInputsAndProperties(string name, bool valid)
    {
        Assert.Equal(valid, SecurityRecord.ValidName(name));
        var record = Example("activity");
        foreach (var prefix in new[] { ArgumentPrefix, PropertyPrefix })
            if (valid)
            {
                Accepts(record, prefix + name, "value");
                Rejects(record, prefix + name, new string('a', 257));
                Rejects(record, prefix + name, 1);
            }
            else
            {
                Rejects(record, prefix + name, "value");
                Rejects(record, prefix + name, 1);
            }
    }

    [Fact]
    public void NamesHaveAFixedMaximumLength()
    {
        string longest = new('a', 64);
        Assert.True(SecurityRecord.ValidName(longest));
        Assert.False(SecurityRecord.ValidName(longest + "a"));
        Assert.False(SecurityRecord.ValidName(null));
        Accepts(Example("activity"), ArgumentPrefix + "A" + longest[1..], "value");
        Rejects(Example("activity"), ArgumentPrefix + "A" + longest, "value");
        Accepts(Example("activity"), PropertyPrefix + "A" + longest[1..], "value");
        Rejects(Example("activity"), PropertyPrefix + "A" + longest, "value");
    }
}

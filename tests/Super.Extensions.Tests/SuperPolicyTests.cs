using System.Text;
using System.Text.Json;
using Super.Shared;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SuperPolicyTests
{
    private const string E = "Super.Extensions.";

    private static SuperPolicy Parse(string text) => SuperPolicy.Parse(Encoding.UTF8.GetBytes(text));
    private static PolicyResult Apply(string key, string rule, string? current)
    {
        var policy = Parse($$$"""{"schemaVersion":1,"id":"a","version":1,"settings":{"{{{key}}}":{{{rule}}}}}""");
        Assert.Empty(policy.Problems);
        return policy.Apply(key, current);
    }

    [Theory]
    // Nobody set a value. The policy fills it in and overrides nothing.
    [InlineData(E + "CaptureOutputArguments", "false", null, "false", false)]
    [InlineData(E + "CaptureOutputArguments", "false", "True", "false", true)]
    [InlineData(E + "CaptureOutputArguments", "false", "False", "False", false)]
    // A text that turns a feature off or stops the run keeps doing that.
    [InlineData(E + "CaptureOutputArguments", "false", "perhaps", "perhaps", false)]
    [InlineData("Super.Siem.CaptureInputs", "false", "", "", false)]
    [InlineData(E + "CaptureLevelRequired", "true", "perhaps", "perhaps", false)]
    [InlineData(E + "CaptureLevelRequired", "true", "false", "true", true)]
    [InlineData("Super.Diagnostics.FlightRecorder.RetentionDays", "5", "none", "none", false)]
    [InlineData("Super.Diagnostics.FlightRecorder.RetentionDays", "5", "", "", false)]
    [InlineData("Super.Diagnostics.FlightRecorder.RetentionDays", "5", "+3", "+3", false)]
    [InlineData("Super.Diagnostics.FlightRecorder.RetentionDays", "5", "0", "0", false)]
    [InlineData("Super.Diagnostics.FlightRecorder.RetentionDays", "5", "5000", "5000", false)]
    [InlineData("Super.Diagnostics.FlightRecorder.RetentionDays", "5", "30", "5", true)]
    [InlineData("Super.Siem.File.RetentionDays", "90", "none", "none", false)]
    [InlineData("Super.Siem.File.RetentionDays", "90", "5000", "5000", false)]
    [InlineData("Super.Audit.Trail.CheckpointRecords", "50", "many", "many", false)]
    // For the trail an empty text is no value.
    [InlineData("Super.Audit.Trail.CheckpointRecords", "50", " ", "50", false)]
    [InlineData("Super.Audit.Trail.CheckpointRecords", "500", "", "200", false)]
    [InlineData(E + "CaptureLevelLimit", "\"Errors\"", "", "", false)]
    // These only turn on what the policy requires.
    [InlineData("Super.Siem.Enabled", "true", "perhaps", "true", true)]
    [InlineData(E + "FailJobOnAttachFailure", "true", "perhaps", "true", true)]
    [InlineData("Super.Siem.Enabled", "true", "false", "true", true)]
    [InlineData("Super.Siem.Enabled", "true", "true", "true", false)]
    [InlineData(E + "MaxValueLength", "100", null, "100", false)]
    [InlineData(E + "MaxValueLength", "100", "500", "100", true)]
    [InlineData(E + "MaxValueLength", "100", "50", "50", false)]
    // The default is stricter than the policy, which must not raise it.
    [InlineData(E + "MaxValueLength", "5000", null, "1024", false)]
    [InlineData(E + "MaxValueLength", "100", "none", "100", true)]
    [InlineData("Super.Siem.File.RetentionDays", "90", null, "90", false)]
    [InlineData("Super.Siem.File.RetentionDays", "90", "30", "90", true)]
    [InlineData("Super.Siem.File.RetentionDays", "90", "365", "365", false)]
    [InlineData("Super.Siem.File.RetentionDays", "3", null, "7", false)]
    [InlineData(E + "CaptureLevelLimit", "\"Errors\"", null, "Errors", false)]
    [InlineData(E + "CaptureLevelLimit", "\"Errors\"", "Inherit", "Errors", false)]
    [InlineData(E + "CaptureLevelLimit", "\"Errors\"", "Span", "Errors", true)]
    [InlineData(E + "CaptureLevelLimit", "\"Errors\"", " Summary ", " Summary ", false)]
    [InlineData(E + "CaptureLevelLimit", "\"Errors\"", "Everything", "Everything", false)]
    [InlineData(E + "SensitiveNames", """["Iban"]""", null, """["Iban"]""", false)]
    [InlineData(E + "SensitiveNames", """["Iban"]""", "Card; Iban", """["Card","Iban"]""", false)]
    [InlineData(E + "AllowedExtensionTypes", """["A","B"]""", null, """["A","B"]""", false)]
    [InlineData(E + "AllowedExtensionTypes", """["A","B"]""", "B", "B", false)]
    [InlineData(E + "AllowedExtensionTypes", """["A","B"]""", "B,C", """["B"]""", true)]
    // An empty list would allow every type for some readers, so a bare array stands for "none".
    [InlineData(E + "AllowedExtensionTypes", """["A"]""", "C", "[]", true)]
    public void EachKindOfSettingOnlyTightens(string key, string rule, string? current, string expected, bool overrides) =>
        Assert.Equal(new(expected, overrides), Apply(key, rule, current));

    [Theory]
    [InlineData("""{"job":{"calls":5}}""", null, """{"job":{"calls":5}}""", false)]
    [InlineData("""{"job":{"calls":5}}""", """{"job":{"calls":3}}""", """{"job":{"calls":3}}""", false)]
    [InlineData("""{"job":{"calls":5}}""", """{"job":{"calls":9},"process":{"cost":{"usd":2.5}}}""", """{"job":{"calls":5},"process":{"cost":{"USD":2.5}}}""", true)]
    // Another budget joins those of the machine and takes nothing away.
    [InlineData("""{"process":{"units":{"AIU":5}}}""", """{"process":{"tokens":9,"units":{"PLTU":1}}}""", """{"process":{"tokens":9,"units":{"AIU":5,"PLTU":1}}}""", false)]
    // The reader counts such a budget as used up.
    [InlineData("""{"job":{"calls":5}}""", "{", "{", false)]
    public void TheLowerLimitOfEachBudgetWins(string rule, string? current, string expected, bool overrides) =>
        Assert.Equal(new(expected, overrides), Apply(PolicySetting.BudgetLimit, rule, current));

    private const string Npx = """{"servers":[{"command":"npx","arguments":["-y","a@1.0.0"],"variables":["KEY","MODE"],"tools":["read_*","list"]}]}""";
    private static string Server(string arguments, string variables, string tools) =>
        $$"""{"servers":[{"command":"npx","arguments":[{{arguments}}],"variables":[{{variables}}],"tools":[{{tools}}]}]}""";

    public static TheoryData<string, string?, string?, bool> ServerLists => new()
    {
        // The policy adds nothing to a project without a list, and repairs none.
        { Npx, null, null, false }, { Npx, "", "", false }, { Npx, "{", "{", false }, { Npx, Npx, Npx, false },
        { """{"servers":[]}""", Npx, """{"servers":[]}""", true },
        { Npx, """{"servers":[{"url":"https://a.example/mcp","tools":["*"]}]}""", """{"servers":[]}""", true },
        { """{"servers":[{"url":"https://A.example:443/mcp","tools":["a"]}]}""", """{"servers":[{"url":"https://a.example/mcp","tools":["*"]}]}""",
            """{"servers":[{"url":"https://a.example/mcp","tools":["a"]}]}""", true },
        // The wider side is open for more arguments, the narrower one stays.
        { Npx, Server("\"-y\",\"*\"", "\"MODE\"", "\"read_file\""), Server("\"-y\",\"a@1.0.0\"", "\"MODE\"", "\"read_file\""), true },
        { Server("\"-y\",\"*\"", "\"KEY\"", "\"*\""), Npx, Server("\"-y\",\"a@1.0.0\"", "\"KEY\"", "\"read_*\",\"list\""), true },
        { Npx, Server("\"-y\"", "", "\"*\""), """{"servers":[]}""", true },
    };

    [Theory, MemberData(nameof(ServerLists))]
    public void AServerNeedsBothLists(string rule, string? current, string? expected, bool overrides) =>
        Assert.Equal(new(expected, overrides), Apply("Super.Mcp.AllowedServers", rule, current));

    [Fact]
    public void LongServerListsNeitherStallTheRunNorAllowMore()
    {
        string Many(string tool, int count) => $$"""{"servers":[{{string.Join(',', Enumerable.Repeat($$"""{"url":"https://a.example/mcp","tools":["{{tool}}"]}""", count))}}]}""";
        string Tools(int count) => Many(string.Join("\",\"", Enumerable.Range(0, count).Select(i => "tool" + i)), 1);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(new(Many("read_*", 1), true), Apply("Super.Mcp.AllowedServers", Many("read_*", 2000), Many("*", 2000)));
        Assert.Equal(new(Tools(1500), false), Apply("Super.Mcp.AllowedServers", Tools(2000), Tools(1500)));
        Assert.Equal(new("""{"servers":[]}""", true), Apply("Super.Mcp.AllowedServers", Tools(3000), Tools(3000)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), clock.Elapsed.ToString());
    }

    [Theory]
    [InlineData("""{"mode":"drop"}""", null, """{"mode":"drop"}""", false)]
    [InlineData("""{"mode":"drop"}""", """{"id":"own","mode":"mask"}""", """{"id":"own","mode":"drop"}""", true)]
    [InlineData("""{"allowListOnly":true}""", """{"allowListOnly":false}""", """{"allowListOnly":true}""", true)]
    [InlineData("""{"patterns":["b"]}""", """{"patterns":["a","b"]}""", """{"patterns":["a","b"]}""", false)]
    [InlineData("""{"properties":["A","B"]}""", """{"properties":["B","C"]}""", """{"properties":["B"]}""", true)]
    [InlineData("""{"properties":["A"]}""", """{"properties":["C"]}""", """{"properties":[],"allowListOnly":true}""", true)]
    // An allow-list without names already permits nothing.
    [InlineData("""{"properties":["A"]}""", """{"allowListOnly":true}""", """{"allowListOnly":true}""", false)]
    [InlineData("""{"allowListOnly":true,"properties":["A"]}""", """{"allowListOnly":true,"properties":[]}""", """{"allowListOnly":true,"properties":[]}""", false)]
    [InlineData("""{"allowListOnly":true,"properties":["A"]}""", """{"allowListOnly":false}""", """{"allowListOnly":true,"properties":["A"]}""", true)]
    [InlineData("""{"mode":"drop"}""", "no JSON", "no JSON", false)]
    [InlineData("""{"patterns":["b"]}""", """{"patterns":"a"}""", """{"patterns":"a"}""", false)]
    [InlineData("""{"mode":"drop"}""", """{"mode":"allow"}""", """{"mode":"allow"}""", false)]
    [InlineData("""{"mode":"drop"}""", """{"unknown":true}""", """{"unknown":true}""", false)]
    [InlineData("""{"mode":"drop"}""", """{"mode":"mask","mode":"mask"}""", """{"mode":"mask","mode":"mask"}""", false)]
    [InlineData("""{"mode":"drop"}""", """{"id":"1a"}""", """{"id":"1a"}""", false)]
    [InlineData("""{"mode":"drop"}""", """{"patterns":["("]}""", """{"patterns":["("]}""", false)]
    [InlineData("""{"allowListOnly":true}""", """{"allowListOnly":"yes"}""", """{"allowListOnly":"yes"}""", false)]
    [InlineData("""{"patterns":["b"]}""", """{"patterns":null}""", """{"patterns":null}""", false)]
    [InlineData("""{"properties":["A"]}""", """{"properties":["A","A"]}""", """{"properties":["A","A"]}""", false)]
    public void TheRedactionPolicyTightensEachMember(string rule, string? current, string expected, bool overrides) =>
        Assert.Equal(new(expected, overrides), Apply(E + "RedactionPolicy", rule, current));

    // Whatever a project writes, applying the policy to its own result must change nothing more.
    [Fact]
    public void ApplyingAPolicyTwiceIsTheSameAsOnce()
    {
        foreach (var setting in PolicySetting.All)
        {
            var rule = setting.Merge switch
            {
                PolicyMerge.OnlyTrue => "true",
                PolicyMerge.OnlyFalse => "false",
                PolicyMerge.Lowest or PolicyMerge.Highest => "5",
                PolicyMerge.LowestLevel => "\"Errors\"",
                PolicyMerge.LowestBudget => """{"job":{"calls":5}}""",
                PolicyMerge.McpServers => """{"servers":[{"url":"https://a.example","tools":["a*"]}]}""",
                PolicyMerge.Redaction => """{"mode":"drop","patterns":["x"],"properties":["A"]}""",
                PolicyMerge.ActivityRules => """[{"type":"A","level":"Off"}]""",
                _ => """["A","B"]"""
            };
            foreach (var current in new[] { null, "", "true", "false", "1", "9999", "Off", "Span", "A;C", """{"mode":"mask"}""",
                         """{"allowListOnly":true}""", """{"properties":["C"]}""", """{"properties":["A","C"]}""", """{"job":{"calls":9,"tokens":1}}""",
                         """{"servers":[{"url":"https://a.example","tools":["*"]},{"command":"npx"}]}""" })
            {
                var once = Apply(setting.Key, rule, current);
                Assert.Equal(new(once.Text, false), Apply(setting.Key, rule, once.Text));
            }
        }
    }

    [Theory]
    [InlineData(E + "CaptureOutputArguments", "true")]
    [InlineData("Super.Siem.Enabled", "false")]
    [InlineData("Super.Siem.Enabled", "\"true\"")]
    [InlineData(E + "MaxValueLength", "0")]
    [InlineData(E + "MaxValueLength", "1.5")]
    [InlineData("Super.Siem.File.RetentionDays", "4000")]
    [InlineData(E + "CaptureLevelLimit", "\"errors\"")]
    [InlineData(E + "CaptureLevelLimit", "\"Inherit\"")]
    [InlineData(E + "SensitiveNames", "\"Iban\"")]
    [InlineData(E + "SensitiveNames", "[\"Iban\",\"Iban\"]")]
    [InlineData(E + "SensitiveNames", "[\" \"]")]
    [InlineData(E + "RedactionPolicy", "{}")]
    [InlineData(E + "RedactionPolicy", """{"mode":"mask"}""")]
    [InlineData(E + "RedactionPolicy", """{"allowListOnly":false}""")]
    [InlineData(E + "RedactionPolicy", """{"patterns":["("]}""")]
    [InlineData(E + "RedactionPolicy", """{"properties":[]}""")]
    [InlineData(E + "RedactionPolicy", """{"id":"x"}""")]
    [InlineData(E + "ActivityRules", "[]")]
    [InlineData(E + "ActivityRules", """[{"level":"Off"}]""")]
    [InlineData(E + "ActivityRules", """[{"type":"A"}]""")]
    [InlineData(E + "ActivityRules", """[{"type":"A","level":"Inherit"}]""")]
    [InlineData(E + "ActivityRules", """[{"type":"A","level":"Span+Arguments"}]""")]
    [InlineData(E + "ActivityRules", """[{"type":"A","level":"Span","arguments":["x"]}]""")]
    [InlineData(E + "ActivityRules", """[{"type":"A","level":"Off","milestone":"m"}]""")]
    [InlineData(E + "ActivityRules", """[{"type":"A","type":"B","level":"Off"}]""")]
    [InlineData("Super.Extensions.CaptureLevel", "\"Off\"")]
    [InlineData("Super.Unknown", "true")]
    [InlineData("Super.Extensions.TestProfile", "true")]
    [InlineData("Super.Audit.Trail.Enabled", "false")]
    [InlineData("Super.Governance.AiBudgetLimit", "{}")]
    [InlineData("Super.Governance.AiBudgetLimit", """{"job":{"units":{}}}""")]
    [InlineData("Super.Governance.AiBudgetLimit", """{"job":{"calls":-1}}""")]
    [InlineData("Super.Mcp.AllowedServers", "[]")]
    [InlineData("Super.Mcp.AllowedServers", """{"servers":[{"url":"https://a.example","command":"npx"}]}""")]
    [InlineData("Super.Mcp.AllowedServers", """{"servers":[{"command":"npx","tool":["a"]}]}""")]
    public void AValueThatCannotTightenIsAGapAndTheOtherRulesStay(string key, string value)
    {
        var policy = Parse($$$"""{"schemaVersion":1,"id":"a","version":1,"settings":{"{{{key}}}":{{{value}}},"Super.AppInsights.Enabled":true}}""");
        var problem = Assert.Single(policy.Problems);
        Assert.Equal((key, true), (problem.Name, problem.Gap));
        Assert.Equal("kept", policy.Apply(key, "kept").Text);
        Assert.Equal("true", policy.Apply("Super.AppInsights.Enabled", "false").Text);
    }

    // The runtime reads the rules of a policy with the parser of the project's rules.
    [Theory]
    [InlineData("""[{"type":"A","level":"Off"},{"displayName":"Pay*","arguments":[]},{"idRef":"X_1","level":"Span+Arguments","arguments":["a"]}]""")]
    [InlineData("""[{"type":"A","displayName":"B","idRef":"C","level":"Summary","arguments":[]}]""")]
    [InlineData("""[{"type":"A","arguments":["x","y"]}]""")]
    public void TheRuntimeAcceptsEveryValidRule(string rules)
    {
        Assert.Null(PolicySetting.Find(E + "ActivityRules")!.Check(JsonDocument.Parse(rules).RootElement));
        Assert.Empty(ActivityRules.Validate(rules));
    }

    // super policy test must say what a run does. Each project rule here selects exactly one of these activities.
    [Fact]
    public void TheOfflineCheckAgreesWithARun()
    {
        string[] caps = ["""{"type":"System.Activities.Statements.WriteLine","level":"Errors"}""", """{"displayName":"Pay*","arguments":["Text"]}""",
            """{"displayName":"Pay invoice","level":"Span"},{"displayName":"*","level":"Off"}""", """{"displayName":"*","level":"Span+Arguments","arguments":["Text"]}"""];
        string[] settings = ["\"level\":\"Off\"", "\"level\":\"Errors\"", "\"level\":\"Span\"", "\"arguments\":[\"Text\"]", "\"level\":\"Span+Arguments\",\"arguments\":[\"Text\",\"Other\"]", "\"milestone\":\"m\""];
        foreach (var cap in caps)
        foreach (var name in new[] { "Pay invoice", "Look up" })
        foreach (var setting in settings)
        {
            var policy = Parse($$$"""{"schemaVersion":1,"id":"a","version":1,"settings":{"{{{E}}}ActivityRules":[{{{cap}}}]}}""");
            Assert.Empty(policy.Problems);
            string own = $$"""[{"type":"System.Activities.Statements.WriteLine","displayName":"{{name}}",{{setting}}}]""";
            using var fixture = new PolicyFixture();
            fixture.Publish(new Dictionary<string, object> { [E + "ActivityRules"] = policy.Find(E + "ActivityRules")! });
            var runtime = System.Reflection.DispatchProxy.Create<UiPath.Robot.Activities.Api.IExecutorRuntime, RecordingExecutorRuntime>();
            var run = new RunConfiguration(new DictionarySettingsReader(new() { [E + "ActivityRules"] = own }), runtime, environment: _ => null, machine: () => fixture.Machine);
            CapturePolicy.Create(run, null).Rules.For(new System.Activities.Statements.WriteLine { DisplayName = name });
            bool lowered = ((RecordingExecutorRuntime)(object)runtime).Messages.Any(line => line.Contains("SUPER-D038"));
            var (certain, possible) = Super.Cli.Policies.ActivityRuleCheck.Compare(policy.Find(E + "ActivityRules"), own, null, null);
            Assert.Empty(possible);
            Assert.True(lowered == certain.Count > 0, $"{cap} {own}: {lowered}");
        }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion":2,"id":"a","version":1,"settings":{}}""")]
    [InlineData("""{"schemaVersion":1,"id":"1a","version":1,"settings":{}}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":0,"settings":{}}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":"1","settings":{}}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":1}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":1,"settings":[]}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":1,"version":2,"settings":{}}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":1,"settings":{"X":1,"X":2}}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":1,"notAfter":"2027-01-01","settings":{}}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":1,"notAfter":null,"settings":{}}""")]
    [InlineData("""{"schemaVersion":1,"id":"a","version":1,"settings":{},}""")]
    [InlineData("""{"schemaVersion":1,"id":"a\ud800","version":1,"settings":{}}""")]
    public void AnUnclearEnvelopeRejectsTheWholePolicy(string text) =>
        Assert.Equal("invalid_policy", Assert.Throws<PolicyException>(() => Parse(text)).Reason);

    [Fact]
    public void ThePolicyKnowsItsHashItsEndAndItsContradictions()
    {
        var text = PolicyFixture.Payload(new Dictionary<string, object>
        {
            [E + "RequiredExtensionTypes"] = new[] { "A", "B" }, [E + "ForbiddenExtensionTypes"] = new[] { "B" },
            [E + "AllowedExtensionTypes"] = new[] { "B" }
        }, version: 7, notAfter: "2027-01-31T12:00:00Z");
        var policy = Parse(text);
        Assert.Equal(new("central", 7, SignedDocument.Hash(Encoding.UTF8.GetBytes(text))), policy.Stamp);
        var end = new DateTimeOffset(2027, 1, 31, 12, 0, 0, TimeSpan.Zero);
        Assert.False(policy.Expired(end));
        Assert.True(policy.Expired(end.AddSeconds(1)));
        // Both rules still apply, so a run has no gap. Its author gets an error.
        Assert.Equal([(E + "RequiredExtensionTypes", false), (E + "RequiredExtensionTypes", false)], policy.Problems.Select(item => (item.Name, item.Gap)));
        // A switch needs the extension that it turns on.
        policy = Parse(PolicyFixture.Payload(new Dictionary<string, object>
        {
            ["Super.Siem.Enabled"] = true, [E + "ForbiddenExtensionTypes"] = new[] { "Super.Siem.Activities.SecurityEventForwarder" }
        }));
        Assert.Equal(("Super.Siem.Enabled", false), (Assert.Single(policy.Problems).Name, policy.Problems[0].Gap));
        Assert.Equal(["Super.Siem.Activities.SecurityEventForwarder"], policy.Required());
    }
}

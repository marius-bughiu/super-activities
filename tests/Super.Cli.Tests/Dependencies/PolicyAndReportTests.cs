using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Corvus.Text.Json.RuntimeEvaluator;
using Super.Cli.Dependencies;
using Super.Cli.Sarif;
using Xunit;
using JsonElement = System.Text.Json.JsonElement;
using JsonValueKind = System.Text.Json.JsonValueKind;

namespace Super.Cli.Tests.Dependencies;

public sealed class PolicyAndReportTests
{
    [Fact]
    public void AFileChangesOnlyWhatItNames()
    {
        var policy = Policy.Parse("""
            // Comments are allowed.
            {"$schema":"x","failOn":"medium","licenses":{"deny":["GPL-3.0-only"]},"feeds":{"approved":["a","b"]},}
            """);
        var standard = Policy.Parse("{}");
        Assert.Equal(Severity.Medium, policy.FailOn);
        Assert.Equal(["GPL-3.0-only"], policy.Licenses.Deny);
        Assert.Equal(standard.Licenses.Denied, policy.Licenses.Denied);
        Assert.Equal(standard.Confusion.PublicFeeds, policy.Confusion.PublicFeeds);
        Assert.Equal(Severity.High, standard.FailOn);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"failOn":"severe"}""")]
    [InlineData("""{"failOn":"low,high"}""")]
    [InlineData("""{"failOn":"High"}""")]
    [InlineData("""{"failOn":" high"}""")]
    [InlineData("""{"failOn":"4"}""")]
    [InlineData("""{"failOn":""}""")]
    [InlineData("""{"signatures":{"mode":"accept,require"}}""")]
    [InlineData("""{"failOn":4}""")]
    [InlineData("""{"failOn":null}""")]
    [InlineData("""{"unknown":1}""")]
    [InlineData("""{"licenses":{"denny":[]}}""")]
    [InlineData("""{"licenses":"off"}""")]
    [InlineData("""{"licenses":{"allow":null}}""")]
    [InlineData("""{"licenses":{"allow":["MIT"],"deny":["mit"]}}""")]
    [InlineData("""{"failOn":"low","failOn":"high"}""")]
    [InlineData("""{"advisories":{"maxSnapshotAgeDays":0}}""")]
    [InlineData("""{"accepted":[{"rule":"*","package":"A","reason":"x"}]}""")]
    [InlineData("""{"accepted":[{"rule":"A","package":"*","reason":"x"}]}""")]
    [InlineData("""{"accepted":[{"rule":"A","package":"A","reason":" "}]}""")]
    [InlineData("""{"accepted":[{"rule":"A","package":"A"}]}""")]
    [InlineData("""{"accepted":[null]}""")]
    public void AMistakeNeverWeakensThePolicySilently(string text) => Assert.Throws<InvalidDataException>(() => Policy.Parse(text));

    // An entry without an effect looks like protection. The message has its place and not its text.
    [Theory]
    [InlineData("advisories.nuget", "[null]", true)]
    [InlineData("advisories.nuget", "[\"nuget.org\"]", true)]
    [InlineData("advisories.nuget", "[\"file:///srv/feed\"]", true)]
    [InlineData("advisories.privateIds", "[null]", true)]
    [InlineData("advisories.privateIds", "[\"\"]", true)]
    [InlineData("advisories.privateIds", "[\"Acme *\"]", true)]
    [InlineData("advisories.privateIds", "[\"Acme.*,Contoso.*\"]", false)]
    [InlineData("licenses.allow", "[null]", true)]
    [InlineData("licenses.allow", "[\" MIT\"]", true)]
    [InlineData("licenses.deny", "[null]", true)]
    [InlineData("licenses.deny", "[\"MIT \"]", true)]
    [InlineData("licenses.deny", "[\"GLP-3.0-only\"]", false)]
    [InlineData("licenses.deny", "[\"GPL-3.0-only OR MIT\"]", false)]
    [InlineData("licenses.deny", "[\"GPL-2.0-only WITH Classpath\"]", false)]
    [InlineData("licenses.deny", "[\"LicenseRef-\"]", false)]
    [InlineData("feeds.approved", "[null]", true)]
    [InlineData("feeds.approved", "[\"  \"]", true)]
    [InlineData("confusion.publicFeeds", "[null]", true)]
    [InlineData("confusion.publicFeeds", "[\"https://feed.example/index.json \"]", true)]
    [InlineData("confusion.reservedIds", "[null]", true)]
    [InlineData("confusion.reservedIds", "[\"Acme .*\"]", true)]
    [InlineData("agentDocs.approvedHosts", "[null]", true)]
    [InlineData("agentDocs.approvedHosts", "[\"*\"]", true)]
    [InlineData("agentDocs.approvedHosts", "[\"https://docs.uipath.com\"]", true)]
    [InlineData("typosquats.knownIds", "[null]", true)]
    [InlineData("typosquats.knownIds", "[\"Acme.*\"]", false)]
    public void AnEntryThatCanNeverMatchIsRefused(string setting, string entries, bool shape)
    {
        string[] names = setting.Split('.');
        string text = $$$"""{"{{{names[0]}}}":{"{{{names[1]}}}":{{{entries}}}}}""";
        string message = Assert.Throws<InvalidDataException>(() => Policy.Parse(text)).Message;
        Assert.StartsWith($"The policy has an invalid entry at {setting}[0]. It must be ", message);
        Assert.DoesNotContain("Acme", message);
        using var schema = Compile(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "dependency-policy.schema.json")), JsonSchemaDialect.Draft202012);
        // The schema has the form of an entry. It cannot have the list of licenses.
        Assert.Equal(!shape, schema.Evaluate(text));
    }

    [Theory]
    [InlineData("GPL-3.0-only")]
    [InlineData("gpl-3.0-ONLY")]
    [InlineData("GPL-3.0")]
    [InlineData("GPL-3.0+")]
    [InlineData("MPL-2.0+")]
    [InlineData("GPL-2.0-only WITH Classpath-exception-2.0")]
    [InlineData("LicenseRef-Acme")]
    public void ADenyListTakesEveryNameThatAPackageCanHave(string license)
    {
        var policy = Policy.Parse($$$"""{"licenses":{"deny":["{{{license}}}"]}}""");
        Assert.False(LicenseCheck.Permits(policy.Licenses, license));
        Assert.True(LicenseCheck.Permits(policy.Licenses, "MIT"));
    }

    // Two names in one value once turned the check off.
    [Fact]
    public void EverySettingWithNamesTakesExactlyOne()
    {
        int settings = 0;
        foreach (var (name, value) in JsonNode.Parse(Policy.DefaultText)!.AsObject())
        {
            if (value is JsonObject group)
                foreach (var (inner, text) in group.Where(item => item.Value is JsonValue && item.Value.GetValueKind() == JsonValueKind.String))
                    Refused($"{name}.{inner}", new JsonObject { [name] = new JsonObject { [inner] = $"{text},{text}" } });
            else if (value?.GetValueKind() == JsonValueKind.String && name != "$schema") Refused(name, new JsonObject { [name] = $"{value},{value}" });
        }
        Assert.Equal(typeof(Policy).Assembly.GetTypes().Where(type => type.Namespace == typeof(Policy).Namespace && type.Name.EndsWith("Policy"))
            .SelectMany(type => type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)).Count(property => property.PropertyType.IsEnum), settings);

        void Refused(string path, JsonObject policy)
        {
            settings++;
            Assert.Contains(path, Assert.Throws<InvalidDataException>(() => Policy.Parse(policy.ToJsonString())).Message);
        }
    }

    [Fact]
    public void ThePublishedSchemaAcceptsTheDefaultAndNamesEverySetting()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "dependency-policy.schema.json");
        using var schema = Compile(File.ReadAllBytes(file), JsonSchemaDialect.Draft202012);
        Assert.True(schema.Evaluate(Policy.DefaultText));
        Assert.True(schema.Evaluate("""{"accepted":[{"rule":"GHSA-1","package":"A","reason":"x","until":"2027-01-01"}]}"""));
        string hash = new('a', 64);
        Assert.True(schema.Evaluate($$"""{"accepted":[{"rule":"SUPER-SUP-003","package":"A","reason":"x","file":"a.md","sha256":"{{hash}}"}]}"""));
        Assert.False(schema.Evaluate("""{"accepted":[{"rule":"SUPER-SUP-003","package":"A","reason":"x","file":"a.md"}]}"""));
        // The command refuses the same entries.
        foreach (string entry in new[] { """{"rule":"SUPER-SUP-003","package":"A","reason":"x"}""", """{"rule":"super-sup-*","package":"A","reason":"x"}""",
                     $$"""{"rule":"SUPER-SUP-003","package":"A","reason":"x","file":" ","sha256":"{{hash}}"}""" })
        {
            string text = $$"""{"accepted":[{{entry}}]}""";
            Assert.Throws<InvalidDataException>(() => Policy.Parse(text));
            Assert.False(schema.Evaluate(text), entry);
        }
        foreach (string wrong in new[] { """{"unknown":1}""", """{"licenses":{"denny":[]}}""", """{"failOn":"severe"}""",
                     """{"accepted":[{"rule":"A","package":"A"}]}""", """{"signatures":{"mode":"always"}}""" })
            Assert.False(schema.Evaluate(wrong), wrong);
        using var defaults = JsonDocument.Parse(Policy.DefaultText);
        using var published = JsonDocument.Parse(File.ReadAllText(file));
        Compare(defaults.RootElement, published.RootElement.GetProperty("properties"));

        static void Compare(JsonElement values, JsonElement properties)
        {
            Assert.Equal(values.EnumerateObject().Select(item => item.Name).Order(), properties.EnumerateObject().Select(item => item.Name).Order());
            foreach (var item in values.EnumerateObject().Where(item => item.Value.ValueKind == JsonValueKind.Object))
                Compare(item.Value, properties.GetProperty(item.Name).GetProperty("properties"));
        }
    }

    [Theory]
    [InlineData("MIT", "", "", true)]
    [InlineData("MIT", "Apache-2.0", "", false)]
    [InlineData("MIT OR GPL-3.0-only", "MIT", "", true)]
    [InlineData("MIT AND GPL-3.0-only", "MIT", "", false)]
    [InlineData("MIT AND GPL-3.0-only", "", "GPL-3.0-only", false)]
    [InlineData("MIT OR GPL-3.0-only", "", "GPL-3.0-only", true)]
    [InlineData("GPL-2.0-only WITH Classpath-exception-2.0", "GPL-2.0-only WITH Classpath-exception-2.0", "", true)]
    [InlineData("GPL-2.0-only WITH Classpath-exception-2.0", "", "GPL-2.0-only", false)]
    // The entry for the pair is more precise than the one for the license.
    [InlineData("GPL-2.0-only WITH Classpath-exception-2.0", "MIT;GPL-2.0-only WITH Classpath-exception-2.0", "GPL-2.0-only", true)]
    [InlineData("GPL-2.0-only", "MIT;GPL-2.0-only WITH Classpath-exception-2.0", "GPL-2.0-only", false)]
    [InlineData("Apache-2.0+", "Apache-2.0", "", false)]
    [InlineData("LicenseRef-Company", "MIT", "", false)]
    [InlineData("LicenseRef-Company", "LicenseRef-Company", "", true)]
    [InlineData("((", "", "", true)]
    [InlineData("((", "", "GPL-3.0-only", false)]
    [InlineData("MIT AND", "MIT", "", false)]
    [InlineData("MIT Apache-2.0", "", "GPL-3.0-only", false)]
    [InlineData("LicenseRef-Company", "", "GPL-3.0-only", true)]
    [InlineData("(MIT OR GPL-3.0-only) AND BSD-2-Clause-FreeBSD", "MIT;BSD-2-Clause-FreeBSD", "", true)]
    // NuGet rejects these whole expressions because of one outdated name or a second suffix.
    [InlineData("MIT AND GPL-3.0", "", "GPL-3.0", false)]
    [InlineData("MIT AND GPL-3.0", "", "GPL-3.0-only", false)]
    [InlineData("GPL-3.0-only AND BSD-2-Clause-FreeBSD", "", "GPL-3.0-only", false)]
    [InlineData("GPL-3.0-only+", "", "GPL-3.0-only", false)]
    [InlineData("GPL-3.0+", "", "GPL-3.0-or-later", false)]
    [InlineData("MIT OR GPL-3.0", "", "GPL-3.0-only", true)]
    [InlineData("MIT WITH Sample-exception", "MIT", "MIT WITH Sample-exception", false)]
    public void EvaluatesLicenseExpressions(string expression, string allow, string deny, bool permitted)
    {
        var policy = new LicensePolicy(allow.Split(';', StringSplitOptions.RemoveEmptyEntries), deny.Split(';', StringSplitOptions.RemoveEmptyEntries), Severity.High, Severity.Info);
        Assert.Equal(permitted, LicenseCheck.Permits(policy, expression));
    }

    [Fact]
    public void AVeryLongOrDeepLicenseCannotExhaustTheStack()
    {
        var policy = new LicensePolicy([], ["GPL-3.0-only"], Severity.High, Severity.Info);
        Assert.False(LicenseCheck.Permits(policy, new string('(', 200_000) + "MIT" + new string(')', 200_000)));
        Assert.True(LicenseCheck.Permits(policy, string.Join(" AND ", Enumerable.Repeat("MIT", 200_000))));
    }

    [Theory]
    [InlineData("UiPath.System.Activities", null)]
    [InlineData("uipath.system.activities", null)]
    [InlineData("UiPath.Sytem.Activities", "UiPath.System.Activities")]
    [InlineData("UiPath.Sysetm.Activities", "UiPath.System.Activities")]
    [InlineData("UiPath-System-Activities", "UiPath.System.Activities")]
    [InlineData("UiPath.ExceI.Activities", "UiPath.Excel.Activities")]
    [InlineData("M.Super.Activitles", "M.Super.Activities")]
    [InlineData("Contoso.Core", "Contoso.C0re")]
    [InlineData("Contoso.System.Activities", null)]
    [InlineData("Newtonsoft.Json", null)]
    public void FindsIdsThatImitateAKnownOne(string id, string? known) => Assert.Equal(known, new IdCheck(["Contoso.C0re"]).Imitates(id));

    [Fact]
    public void KnownIdsIncludeEveryPackageOfThisRepository()
    {
        using var release = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "release.json")));
        var known = Policy.Resource("known-ids.txt").Split('\n', StringSplitOptions.TrimEntries);
        Assert.All(release.RootElement.GetProperty("packages").EnumerateObject(), package => Assert.Contains(package.Name, known));
        var check = new IdCheck([]);
        Assert.All(known.Where(id => id.Length > 0), id => Assert.True(id[0] == '#' || check.Imitates(id) == null, id));
    }

    [Fact]
    public void SarifIsValidAndHasTheFieldsThatCodeScanningUses()
    {
        string manifest = AuditFixture.Manifest(("Sample.First", "[1.0.0]"), ("Sample.Second", "[1.0.0]"));
        byte[] bytes = AuditWriter.ToSarif(Report(), (manifest, "robots/Order%20Process/project.json"));
        ValidSarif(bytes);
        using var document = JsonDocument.Parse(bytes);
        var run = document.RootElement.GetProperty("runs")[0];
        var rules = run.GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray().ToDictionary(rule => rule.GetProperty("id").GetString()!);
        Assert.Equal("8.0", rules["GHSA-8g4q-xg66-9fp4"].GetProperty("properties").GetProperty("security-severity").GetString());
        Assert.False(rules["prerelease-version"].GetProperty("properties").TryGetProperty("security-severity", out _));
        foreach (var rule in rules.Values)
        {
            Assert.InRange(rule.GetProperty("shortDescription").GetProperty("text").GetString()!.Length, 1, 1024);
            Assert.InRange(rule.GetProperty("fullDescription").GetProperty("text").GetString()!.Length, 1, 1024);
            Assert.NotEmpty(rule.GetProperty("help").GetProperty("text").GetString()!);
        }
        var results = run.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(["error", "warning", "note"], results.Select(result => result.GetProperty("level").GetString()));
        Assert.Equal(3, results.Select(result => result.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString()).Distinct().Count());
        var place = results[0].GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("robots/Order%20Process/project.json", place.GetProperty("artifactLocation").GetProperty("uri").GetString());
        // The finding is in a dependency of the second entry.
        int line = place.GetProperty("region").GetProperty("startLine").GetInt32();
        Assert.Contains("Sample.Second", manifest.Split('\n')[line - 1]);
        Assert.Equal("not-checked/advisories", run.GetProperty("invocations")[0].GetProperty("toolExecutionNotifications")[0]
            .GetProperty("descriptor").GetProperty("id").GetString());

        ValidSarif(AuditWriter.ToSarif(Report() with { Findings = [], Gaps = [] }, null));
        ValidSarif(new SarifLog("Tool", "Root", [], [], new { }).Write());
    }

    [Fact]
    public void AFingerprintSurvivesANewVersionAndAMovedLine()
    {
        string[] Prints(AuditReport report, string manifest)
        {
            using var document = JsonDocument.Parse(AuditWriter.ToSarif(report, (manifest, "project.json")));
            return document.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
                .Select(result => result.GetProperty("partialFingerprints").GetProperty("superDependency/v1").GetString()!).ToArray();
        }
        var moved = Report() with { Findings = Report().Findings.Select(finding => finding with { Package = Package(finding.Package.Id, "3.0.0") }).ToArray() };
        Assert.Equal(Prints(Report(), "{}"), Prints(moved, "\n\n{}"));
    }

    [Fact]
    public void HostileNamesCannotChangeTheTerminalOrFakeALine()
    {
        const string hostile = "bad\u001b[2J\nPackages\u202e\u2028\u0085 {0}";
        var package = Package("Sample", "1.0.0") with { Path = [hostile, "Sample"], Origin = hostile };
        var report = Report() with
        {
            Target = hostile, Findings = [new("GHSA-1", "Title", Severity.High, package, hostile, "Help")],
            Packages = [new(package with { Requests = [(hostile, hostile)] }, hostile, "found", null)],
            Gaps = [new(hostile[..3], hostile, hostile)]
        };
        using var table = new StringWriter { NewLine = "\n" };
        AuditWriter.Table(report, table);
        Assert.DoesNotContain(table.ToString(), character => character != '\n' && (char.IsControl(character) || character is '\u202e' or '\u2028'));
        Assert.DoesNotContain("\nPackages?", table.ToString());
        ValidSarif(AuditWriter.ToSarif(report, null));
        Assert.DoesNotContain("\u001b", Encoding.UTF8.GetString(AuditWriter.ToJson(report)), StringComparison.Ordinal);
        Assert.Equal("aaa...", Printable.Clean(new string('a', 10), 3));
    }

    private static AuditPackage Package(string id, string version, params string[] path) =>
        new(new(id, version, null, "unsigned", "MIT", null, [], [])) { Path = path, Origin = "project.json" };

    private static AuditReport Report() => new("OrderProcess 1.0.0", true, AuditFixture.Now, null, Severity.High, [],
    [
        new("GHSA-8g4q-xg66-9fp4", "Package with a known vulnerability", Severity.High, Package("System.Text.Json", "8.0.4", "Sample.Second", "System.Text.Json"),
            "Denial of service", "Update.") { Link = AdvisoryId.Link("GHSA-8g4q-xg66-9fp4"), Aliases = ["CVE-2024-43485"] },
        new("prerelease-version", "Prerelease version", Severity.Medium, Package("Sample.First", "1.0.0-beta", "Sample.First"), "A prerelease.", "Use a stable version."),
        new("unknown-license", "License without an SPDX expression", Severity.Info, Package("Sample.First", "1.0.0-beta", "Sample.First"), "No license.", "Read the terms.")
    ], [], [new("advisories", "OSV", "api.osv.dev cannot be reached."), new("advisories", "A 1.0.0", "No data.", Blocks: false)]);

    internal static void ValidSarif(byte[] report)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(AuditFixture.Data("sarif-2.1.0/sarif-schema-2.1.0.json").ReplaceLineEndings("\n"));
        // The official file with Errata 01. See Data/README.md.
        Assert.Equal("c3b4bb2d6093897483348925aaa73af03b3e3f4bd4ca38cef26dcb4212a2682e", Convert.ToHexStringLower(SHA256.HashData(bytes)));
        using var schema = Compile(bytes, JsonSchemaDialect.Draft4);
        string text = Encoding.UTF8.GetString(report);
        Assert.True(schema.Evaluate(text), text);
        Assert.False(schema.Evaluate(text.Replace("\"version\": \"2.1.0\"", "\"version\": \"2.0.0\"")));
    }

    internal static JsonSchemaEvaluator Compile(byte[] schema, JsonSchemaDialect dialect) => JsonSchemaEvaluator.Compile(schema, new JsonSchemaEvaluatorOptions
    {
        DefaultDialect = dialect, CodeGeneration = JsonSchemaCodeGeneration.Disabled, CompileRegularExpressions = false,
        DocumentResolver = null, FallbackDocumentResolver = null, AssertFormat = true
    });
}

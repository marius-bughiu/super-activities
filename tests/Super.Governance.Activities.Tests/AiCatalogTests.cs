using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Super.Extensions;
using Super.Json.Activities;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using Xunit;
using static Super.Extensions.Tests.AnalyzerProxy;

namespace Super.Governance.Activities.Tests;

public sealed class AiCatalogTests
{
    private static string Resource(string file)
    {
        using var stream = typeof(AiCatalog).Assembly.GetManifestResourceStream("Super.Governance.Activities.Data." + file)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Theory]
    [InlineData("ai-activities.json")]
    [InlineData("llm-hosts.json")]
    public void TheDataFollowsItsPublishedSchemaAndNamesItsSources(string file)
    {
        string text = Resource(file);
        Assert.Empty(JsonSchemaValidator.Validate(text, AiUsageData.Read("catalog.schema.json")));
        using var json = JsonDocument.Parse(text);
        Assert.Matches(@"\A20\d\d-\d\d-\d\d\z", json.RootElement.GetProperty("version").GetString());
        foreach (var list in new[] { "activities", "connectors", "hosts" })
        {
            if (!json.RootElement.TryGetProperty(list, out var entries)) continue;
            Assert.All(entries.EnumerateObject(), item =>
            {
                Assert.True(item.Value.TryGetProperty("verified", out _), item.Name);
                Assert.False(string.IsNullOrWhiteSpace(item.Value.GetProperty("source").GetString()));
            });
            Assert.Equal(entries.EnumerateObject().Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), entries.EnumerateObject().Count());
        }
    }

    // tools/siem/check.py reads the same file and looks each type up in the pinned archive of UiPath.
    [Fact]
    public void EveryVerifiedActivityIsInAPinnedPackageAndTheGuideListsTheOthers()
    {
        using var pins = JsonDocument.Parse(AiUsageData.Read("packages.json"));
        var pinned = pins.RootElement.EnumerateArray().SelectMany(item => item.GetProperty("types").EnumerateObject()).Select(item => item.Name).ToHashSet();
        string guide = AiUsageData.Read("guide.md");
        using var json = JsonDocument.Parse(Resource("ai-activities.json"));
        foreach (var item in json.RootElement.GetProperty("activities").EnumerateObject())
            Assert.True(item.Value.GetProperty("verified").GetBoolean() ? pinned.Contains(item.Name) : guide.Contains(item.Name[..item.Name.LastIndexOf('.')]), item.Name);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("""{"version":"mine","activities":{"Contoso.Ask":{"kind":"model","units":{"AIU":1.5}}}}""", true)]
    [InlineData("""{"activities":{"Contoso.Call":{"kind":"tool","hostIn":"Url"},"Contoso.Old":null}}""", true)]
    [InlineData("""{"hosts":{"*.contoso.test":{},"localhost:8000":{}},"agents":["Triage"]}""", true)]
    [InlineData("""{"activities":{"Contoso.Step":{"kind":"connector","connectorIn":"Design"},"Contoso.Other":{"kind":"tool","connectorIn":"Design"}}}""", true)]
    [InlineData("""{"activities":{"Contoso.Step":{"kind":"connector"}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Step":{"kind":"connector","hostIn":"Url"}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Step":{"kind":"connector","connectorIn":""}}}""", false)]
    [InlineData("""{"connectors":{"x":{"kind":"connector"}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Call":{"kind":"tool","hostIn":""}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Run":{"kind":"agent","agentIn":null}}}""", false)]
    [InlineData("""{"activities":{"":{"kind":"tool"}}}""", false)]
    [InlineData("""{"connectors":{"":null}}""", false)]
    [InlineData("""{"hosts":{"*":{}}}""", false)]
    [InlineData("""{"hosts":{"*.a":{}}}""", false)]
    [InlineData("[]", false)]
    [InlineData("""{"activity":{}}""", false)]
    [InlineData("""{"activities":{"Contoso.Ask":{}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Ask":{"kind":"other"}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Ask":{"kind":"model","units":{"AIU":-1}}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Ask":{"kind":"model","units":{"A-B":1}}}}""", false)]
    [InlineData("""{"activities":{"Contoso.Ask":{"kind":"model","unit":1}}}""", false)]
    [InlineData("""{"connectors":{"x":"genai"}}""", false)]
    [InlineData("""{"hosts":{"https://contoso.test/":{}}}""", false)]
    [InlineData("""{"agents":[1]}""", false)]
    [InlineData("""{"agents":{}}""", false)]
    public void TheParserAndThePublishedSchemaAgreeOnCatalogs(string text, bool valid)
    {
        Assert.Equal(valid, AiCatalog.Validate(text).Length == 0);
        Assert.Equal(valid, JsonSchemaValidator.Validate(text, AiUsageData.Read("catalog.schema.json")).Length == 0);
    }

    // Studio's analyzer can load the package without the runtime of Super, for example from the rules folder.
    [Fact]
    public void TheRulesLoadWithoutTheRuntimePackages()
    {
        var context = new WithoutSuper();
        var assembly = context.LoadFromAssemblyPath(typeof(SecurityAnalyzerRules).Assembly.Location);
        Assert.Throws<FileNotFoundException>(() => assembly.GetType(typeof(AiUsageExtension).FullName!, throwOnError: true));
        var rules = (IRegisterAnalyzerConfiguration)Activator.CreateInstance(assembly.GetType(typeof(SecurityAnalyzerRules).FullName!, throwOnError: true)!)!;
        var added = new List<Rule>();
        rules.Initialize(For<IAnalyzerConfigurationService>((_, args) => { added.Add((Rule)args![0]!); return null; }));
        Assert.Equal(RuleRunner.Rules().Count, added.Count);
        // The rules for AI steps read the lists of this package and the format of the MCP package.
        foreach (string id in new[] { "SUPER-AI-003", "SUPER-AI-004", "SUPER-AI-005", "SUPER-AI-006", "SUPER-AI-007" })
        {
            var rule = (Rule<IWorkflowModel>)added.Single(rule => rule.Id == id);
            if (rule.Parameters.TryGetValue("AllowedMcpServers", out var servers))
                servers.Value = """{"servers":[]}""";
            var result = rule.Inspect(new XamlModel(RuleRunner.Project()).Workflow(RuleFixtureTests.Fixture(id, "VisualBasic"), "Main.xaml"), rule);
            Assert.True(result.HasErrors);
            Assert.All(result.InspectionMessages, message => Assert.DoesNotContain("could not finish", message.Message));
        }
        Assert.DoesNotContain(context.Assemblies, item => item.GetName().Name!.StartsWith("Super.Extensions", StringComparison.Ordinal));
        context.Unload();
    }

    private sealed class WithoutSuper() : AssemblyLoadContext("Analyzer", isCollectible: true)
    {
        // The other assemblies come from the host, as in Studio.
        protected override Assembly? Load(AssemblyName name) =>
            name.Name!.StartsWith("Super.Extensions", StringComparison.Ordinal) ? throw new FileNotFoundException(name.Name) : null;
    }
}

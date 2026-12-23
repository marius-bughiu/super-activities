using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions.Tests;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

// docs/rules.json reserves every SUPER rule ID. Analyzer hosts load the rules of all installed
// packages together, so an ID has to be unique across packages and must not look like a UiPath ID.
public sealed class RuleRegistryTests
{
    private const string Documentation = "https://github.com/marius-bughiu/super-activities/blob/main/docs/";
    private static readonly string Docs = Path.Combine(AppContext.BaseDirectory, "docs");

    private sealed record Entry(string Id, string Package, string Scope, string Level, string Doc);
    private sealed record Registry(Dictionary<string, string> Families, string[] UiPathPrefixes, Entry[] Rules);

    private static Registry Load() => JsonSerializer.Deserialize<Registry>(
        File.ReadAllBytes(Path.Combine(Docs, "rules.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public void RegistryListsTheRulesThatThePackagesRegister() => Assert.Empty(Problems(Load(), Registered()));

    // The list of assemblies is written by hand. A package outside of it could register any rule.
    [Fact]
    public void EveryPackageThatCanHoldRulesIsChecked()
    {
        using var release = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "release.json")));
        string[] withoutUiPath = ["M.Super.Extensions.Abstractions", "M.Super.Extensions.Core", "M.Super.Cli"];
        Assert.Equal(release.RootElement.GetProperty("packages").EnumerateObject().Select(package => package.Name).Except(withoutUiPath).Order(),
            MetadataTests.ShippingAssemblies.Select(name => "M." + name).Order());
    }

    [Fact]
    public void DescribesEachConflict()
    {
        var registry = Load();
        var registered = Registered();
        Entry first = registry.Rules[0];
        var (package, rule) = registered[0];

        string[] Check(params Entry[] extra) => Problems(registry with { Rules = [.. registry.Rules, .. extra] }, registered);
        Assert.Equal(["SUPER-001 is listed 2 times."], Check(first));
        Assert.Equal(["ST-SEC-010 uses the UiPath prefix ST.", "ST-SEC-010 is not registered by M.Super.Extensions."],
            Check(first with { Id = "ST-SEC-010" }));
        Assert.Equal(["SUPER-XYZ-001 has no reserved family.", "SUPER-XYZ-001 is not registered by M.Super.Extensions."],
            Check(first with { Id = "SUPER-XYZ-001" }));

        string[] Change(Entry entry) => Problems(registry with { Rules = [entry, .. registry.Rules[1..]] }, registered);
        Assert.Equal(["SUPER-001 is Error in Workflow scope, not Info in Project scope."], Change(first with { Level = "Info", Scope = "Project" }));
        Assert.Equal(["SUPER-001 has no guide at governance.md#missing."], Change(first with { Doc = "governance.md#missing" }));
        Assert.Equal(["SUPER-001 is not registered by M.Super.Other.", "SUPER-001 of M.Super.Extensions is not listed."],
            Change(first with { Package = "M.Super.Other" }));

        Assert.Equal(["SUPER-001 is registered 2 times."], Problems(registry, [.. registered, (package, rule)]));
        Assert.Equal(["SUPER-001 is not registered by M.Super.Extensions."], Problems(registry, registered[1..]));
        Assert.Equal(["SUPER-001 of M.Super.Extensions is not listed."], Problems(registry with { Rules = registry.Rules[1..] }, registered));
    }

    // The first column of the table in each guide names the rule and the second its severity.
    [Fact]
    public void GuidesListTheDefaultSeverityOfEachRule()
    {
        foreach (var guide in Load().Rules.GroupBy(rule => rule.Doc.Split('#')[0]))
        {
            var rows = File.ReadLines(Path.Combine(Docs, guide.Key))
                .Select(line => Regex.Match(line, @"^\| \[?(SUPER-[A-Z0-9-]+)(?:\]\([^)]*\))? \| (\w+) \|")).Where(row => row.Success);
            Assert.Equal(guide.Select(rule => (rule.Id, rule.Level)), rows.Select(row => (row.Groups[1].Value, row.Groups[2].Value)));
        }
    }

    // A null value in a ruleset keeps the default, so the sample does not freeze a list of names.
    [Fact]
    public void PolicySampleSetsEveryRuleAndParameterToItsDefault()
    {
        using var policy = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Docs, "RuleConfig.json")));
        var configured = policy.RootElement.GetProperty("Rules").EnumerateArray().ToDictionary(rule => rule.GetProperty("Id").GetString()!);
        Assert.All(configured.Values, rule => Assert.True(rule.GetProperty("IsEnabled").GetBoolean()));

        Assert.True(configured.Remove("ST-USG-027", out var required));
        Assert.Equal("Error", required.GetProperty("ErrorLevel").GetString());
        var parameter = Assert.Single(required.GetProperty("Parameters").EnumerateArray());
        Assert.Equal("RequiredPackages", parameter.GetProperty("Name").GetString());
        Assert.Equal("M.Super.Extensions", parameter.GetProperty("Value").GetString());

        var rules = Registered().Select(entry => entry.Rule).ToArray();
        Assert.Equal(rules.Select(rule => rule.Id).Order(), configured.Keys.Order());
        foreach (var rule in rules)
        {
            Assert.True(rule.DefaultIsEnabled, rule.Id);
            Assert.Equal(rule.DefaultErrorLevel.ToString(), configured[rule.Id].GetProperty("ErrorLevel").GetString());
            var parameters = configured[rule.Id].GetProperty("Parameters").EnumerateArray().ToArray();
            Assert.Equal(rule.Parameters.Keys, parameters.Select(value => value.GetProperty("Name").GetString()!));
            Assert.All(parameters, value => Assert.Equal(JsonValueKind.Null, value.GetProperty("Value").ValueKind));
        }
    }

    private static string[] Problems(Registry registry, IReadOnlyList<(string Package, Rule Rule)> registered)
    {
        var problems = new List<string>();
        foreach (var same in registry.Rules.GroupBy(rule => rule.Id).Where(rules => rules.Count() > 1))
            problems.Add($"{same.Key} is listed {same.Count()} times.");
        foreach (var same in registered.GroupBy(entry => entry.Rule.Id).Where(rules => rules.Count() > 1))
            problems.Add($"{same.Key} is registered {same.Count()} times.");

        foreach (var entry in registry.Rules)
        {
            string prefix = entry.Id.Split('-')[0];
            if (registry.UiPathPrefixes.Contains(prefix))
                problems.Add($"{entry.Id} uses the UiPath prefix {prefix}.");
            else if (!Regex.IsMatch(entry.Id, @"\A.+-\d{3}\z") || !registry.Families.ContainsKey(entry.Id[..^4]))
                problems.Add($"{entry.Id} has no reserved family.");
            if (!HasGuide(entry.Doc))
                problems.Add($"{entry.Id} has no guide at {entry.Doc}.");

            if (registered.FirstOrDefault(actual => actual.Package == entry.Package && actual.Rule.Id == entry.Id).Rule is not { } rule)
                problems.Add($"{entry.Id} is not registered by {entry.Package}.");
            else if ((Scope(rule), rule.DefaultErrorLevel.ToString()) is var (scope, level) && (scope, level) != (entry.Scope, entry.Level))
                problems.Add($"{entry.Id} is {level} in {scope} scope, not {entry.Level} in {entry.Scope} scope.");
            else if (!string.IsNullOrEmpty(rule.DocumentationLink) && rule.DocumentationLink != Documentation + entry.Doc)
                problems.Add($"{entry.Id} links to {rule.DocumentationLink}.");
        }
        problems.AddRange(registered.Where(actual => !registry.Rules.Any(entry => entry.Id == actual.Rule.Id && entry.Package == actual.Package))
            .Select(actual => $"{actual.Rule.Id} of {actual.Package} is not listed.").Distinct());
        return problems.ToArray();
    }

    // GitHub builds the anchor from the heading.
    private static bool HasGuide(string doc) => doc.Split('#') is [var file, var anchor] && File.Exists(Path.Combine(Docs, file))
        && File.ReadLines(Path.Combine(Docs, file)).Any(line => line.StartsWith('#')
            && Regex.Replace(line.TrimStart('#').Trim().ToLowerInvariant(), "[^a-z0-9 -]", "").Replace(' ', '-') == anchor);

    private static string Scope(Rule rule) => rule.GetType().GetGenericArguments()[0].Name switch
    {
        "IActivityModel" => "Activity",
        "IWorkflowModel" => "Workflow",
        "IProjectModel" => "Project",
        var other => other,
    };

    private static List<(string Package, Rule Rule)> Registered()
    {
        var rules = new List<(string, Rule)>();
        foreach (string name in MetadataTests.ShippingAssemblies)
            foreach (var type in Assembly.Load(name).GetExportedTypes().Where(type => type.IsAssignableTo(typeof(IRegisterAnalyzerConfiguration))))
                ((IRegisterAnalyzerConfiguration)Activator.CreateInstance(type)!).Initialize(AnalyzerProxy.For<IAnalyzerConfigurationService>((member, args) =>
                {
                    if (member != nameof(IAnalyzerConfigurationService.AddRule))
                        throw new NotSupportedException(member);
                    rules.Add(("M." + name, (Rule)args![0]!));
                    return null;
                }));
        return rules;
    }
}

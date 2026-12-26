using System.Diagnostics;
using System.Xml.Linq;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using Xunit;

namespace Super.Governance.Activities.Tests;

// Each fixture marks the activities that its rule must report with "Review:" in the name. All
// other activities in the file are counterexamples.
public sealed class RuleFixtureTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("super-governance-").FullName;

    public RuleFixtureTests() => File.WriteAllText(Path.Combine(_folder, "project.json"),
        """{ "targetFramework": "Windows", "runtimeOptions": { "excludedLoggedData": ["Private:*", "*password*"] } }""");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string, string, bool> Cases()
    {
        var cases = new TheoryData<string, string, bool>();
        foreach (var rule in RuleRunner.Rules().OfType<Rule<IWorkflowModel>>())
            foreach (string language in new[] { "VisualBasic", "CSharp" })
                foreach (bool nested in new[] { false, true })
                    cases.Add(rule.Id, language, nested);
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ReportsTheMarkedActivitiesAndNothingElse(string id, string language, bool nested)
    {
        var fixture = Fixture(id, language);
        var result = RuleRunner.Run(id, Saved(fixture, language, nested: nested));

        var findings = result.InspectionMessages.Cast<ActivityMessage>().ToArray();
        Assert.Equal(Marked(fixture), findings.Select(finding => finding.ActivityDisplayName).Distinct().Order());
        Assert.True(result.HasErrors);
        Assert.Equal(TraceLevel.Error, result.ErrorLevel);
        Assert.EndsWith("#" + id.ToLowerInvariant(), result.DocumentationLink);
        Assert.False(string.IsNullOrWhiteSpace(result.RecommendationMessage));
        Assert.All(findings, finding =>
        {
            Assert.False(Synthetic.Reveals(finding.Message), "A message contains the value it reports.");
            Assert.StartsWith($"\"{finding.ActivityDisplayName}\": ", finding.Message);
            Assert.False(string.IsNullOrEmpty(finding.ActivityId));
        });
    }

    // One rule that compares a name with its usual spelling fails here.
    [Theory]
    [MemberData(nameof(VisualBasicCases))]
    public void VisualBasicFindingsDoNotDependOnCase(string id, bool lower)
    {
        var fixture = Fixture(id, "VisualBasic");
        string Change(string code) => Synthetic.Recase(code)[lower ? 1 : 0];
        foreach (var element in fixture.DescendantsAndSelf())
        {
            foreach (var attribute in element.Attributes())
                if (attribute.Value is ['[', .., ']'] || attribute.Name.LocalName == "ExpressionText" || attribute.Name.LocalName == "Code" && (string?)element.Attribute("Language") == "VBNet")
                    attribute.Value = Change(attribute.Value);
            if (!element.HasElements && element.Value.Trim() is ['[', .., ']'] expression)
                element.Value = Change(expression);
        }
        var result = RuleRunner.Run(id, Saved(fixture, "VisualBasic"));
        Assert.Equal(Marked(fixture), result.InspectionMessages.Cast<ActivityMessage>().Select(finding => finding.ActivityDisplayName).Distinct().Order());
    }

    public static TheoryData<string, bool> VisualBasicCases()
    {
        var cases = new TheoryData<string, bool>();
        foreach (var rule in RuleRunner.Rules().OfType<Rule<IWorkflowModel>>())
            foreach (bool lower in new[] { false, true })
                cases.Add(rule.Id, lower);
        return cases;
    }

    // tools/robot-checks/rules.py analyzes the same files with the UiPath CLI. There an activity
    // starts with the ID of the rule that must report it.
    [Theory]
    [InlineData("VisualBasic", "Main")]
    [InlineData("VisualBasic", "Desktop")]
    [InlineData("CSharp", "Main")]
    [InlineData("CSharp", "Desktop")]
    public void WorkflowsForTheCliNameTheRuleThatReportsEachActivity(string language, string name)
    {
        var fixture = XElement.Parse(Synthetic.Fill(File.ReadAllText(Path.Combine(Cli, language, name + ".xaml"))));
        var workflow = Saved(fixture, language, name + ".xaml");
        var expected = fixture.Descendants().Attributes("DisplayName").Select(name => name.Value)
            .Where(name => name.StartsWith("SUPER-", StringComparison.Ordinal)).Select(name => (name.Split(' ')[0], name));
        var findings = RuleRunner.Rules().OfType<Rule<IWorkflowModel>>().SelectMany(rule =>
            RuleRunner.Run(rule.Id, workflow).InspectionMessages.Cast<ActivityMessage>(), (rule, finding) => (rule.Id, finding.ActivityDisplayName));
        Assert.Equal(expected.Order(), findings.Order());
    }

    // The rules read any XML. The condition of a loop is an activity, unlike the one of If, and only the runtime refuses an argument there.
    [Theory]
    [InlineData("Cli/VisualBasic/Main.xaml")]
    [InlineData("Cli/CSharp/Main.xaml")]
    [InlineData("Fixtures/VisualBasic/SUPER-AI-007.xaml")]
    [InlineData("Fixtures/CSharp/SUPER-AI-007.xaml")]
    public void TheRuntimeAcceptsTheConditionsOfTheLoops(string file)
    {
        var document = XElement.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)));
        var loops = document.Descendants().Where(element => element.Name.LocalName is "While" or "InterruptibleWhile" or "InterruptibleDoWhile").ToArray();
        Assert.NotEmpty(loops);
        var context = new System.Xaml.XamlSchemaContext([typeof(System.Activities.Activity).Assembly,
            typeof(Microsoft.VisualBasic.Activities.VisualBasicValue<>).Assembly, typeof(object).Assembly]);
        foreach (var condition in loops.Select(loop => loop.Elements().Single(child => child.Name.LocalName.EndsWith(".Condition", StringComparison.Ordinal))))
        {
            // The activities of UiPath are not here, and their loops have the same property.
            var loop = new XElement(document.Name.Namespace + "While", document.Attributes().Where(attribute => attribute.IsNamespaceDeclaration),
                new XElement(document.Name.Namespace + "While.Condition", condition.Elements()));
            using var reader = new System.Xaml.XamlXmlReader(loop.CreateReader(), context);
            Assert.NotNull(Assert.IsType<System.Activities.Statements.While>(System.Xaml.XamlServices.Load(reader)).Condition);
        }
    }

    [Fact]
    public void SettingsForTheCliHoldOneCredential()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Data"));
        File.WriteAllText(Path.Combine(_folder, "Data", "settings.json"), Synthetic.Fill(File.ReadAllText(Path.Combine(Cli, "Data", "settings.json"))));
        Assert.Equal(["Data/settings.json: hardcoded password in OrderSystem.Password."],
            RuleRunner.Run("SUPER-SEC-002", RuleRunner.Project(_folder)).Messages);
    }

    // The model of a cross-platform project on Linux had no annotations, and the file has them.
    [Theory]
    [InlineData("SUPER-AI-006", "VisualBasic")]
    [InlineData("SUPER-AI-006", "CSharp")]
    [InlineData("SUPER-SEC-001", "VisualBasic")]
    [InlineData("SUPER-SEC-001", "CSharp")]
    public void AnnotationsComeFromTheFileIfTheModelHasNone(string id, string language)
    {
        var fixture = Fixture(id, language);
        var result = RuleRunner.Run(id, Saved(fixture, language, annotations: false));
        Assert.Equal(Marked(fixture), result.InspectionMessages.Cast<ActivityMessage>().Select(finding => finding.ActivityDisplayName).Distinct().Order());
    }

    // A project from Windows can name its files with backslashes on Linux too.
    [Fact]
    public void AFileInASubfolderIsFound()
    {
        var fixture = Fixture("SUPER-AI-007", "VisualBasic");
        Directory.CreateDirectory(Path.Combine(_folder, "Orders"));
        XamlModel.Save(fixture, _folder, Path.Combine("Orders", "Main.xaml"));
        var result = RuleRunner.Run("SUPER-AI-007", new XamlModel(RuleRunner.Project(_folder)).Workflow(fixture, "Orders\\Main.xaml"));
        Assert.Equal(Marked(fixture), result.InspectionMessages.Cast<ActivityMessage>().Select(finding => finding.ActivityDisplayName).Distinct().Order());
    }

    private IWorkflowModel Saved(XElement fixture, string language, string path = "Main.xaml", bool nested = false, bool annotations = true)
    {
        XamlModel.Save(fixture, _folder, path);
        return new XamlModel(RuleRunner.Project(_folder, language == "CSharp"), nested, annotations).Workflow(fixture, path);
    }

    private static readonly string Cli = Path.Combine(AppContext.BaseDirectory, "Cli");

    private static string[] Marked(XElement fixture) => fixture.Descendants().Attributes("DisplayName")
        .Select(name => name.Value).Where(name => name.Contains("Review:", StringComparison.Ordinal)).Order().ToArray();

    internal static XElement Fixture(string id, string language)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", language, id + ".xaml"));
        return XElement.Parse(Synthetic.Fill(text));
    }
}

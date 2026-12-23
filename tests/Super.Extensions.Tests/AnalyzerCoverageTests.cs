using System.Diagnostics;
using System.Xml.Linq;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Activities.Api.Settings;
using UiPath.Studio.Analyzer.Models;
using Xunit;
using static Super.Extensions.Tests.SuperInitializeAnalyzerTests;
using static Super.Extensions.Tests.SuperInitializeAnalyzerTests.AnalyzerProxy;

namespace Super.Extensions.Tests;

public sealed class AnalyzerCoverageTests
{
    private const string Marker = "synthetic-project-value";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryRegisteredRuleHasAnExampleAndCounterexample(bool review)
    {
        var rules = AllRules(service => Connect(service, review));
        var project = Project(review);
        foreach (var rule in rules)
        {
            rule.ErrorLevel = TraceLevel.Warning;
            var result = Inspect(rule, project);
            Assert.Equal(review, result.HasErrors);
            if (!review)
            {
                Assert.Empty(result.Messages);
                continue;
            }
            Assert.Equal(TraceLevel.Warning, result.ErrorLevel);
            var message = Assert.Single(result.Messages);
            Assert.False(string.IsNullOrWhiteSpace(result.RecommendationMessage));
            Assert.DoesNotContain(Marker, message + result.RecommendationMessage);
            Assert.DoesNotContain("Private: order", message);
        }
    }

    [Fact]
    public void SettingsCanArriveBeforeOrAfterRulesAndNeverLeakToAnotherService()
    {
        var project = Project(true);
        var first = AllRules(service => Connect(service, true));
        var second = AllRules();
        var third = AllRules(service => Connect(service, false));
        foreach (var id in new[] { "SUPER-005", "SUPER-006" })
        {
            Assert.True(Inspect(first.Single(r => r.Id == id), project).HasErrors);
            Assert.False(Inspect(second.Single(r => r.Id == id), project).HasErrors);
            // The first project's private activity still merits review with the safe reader's allow-list.
            Assert.Equal(id == "SUPER-005", Inspect(third.Single(r => r.Id == id), project).HasErrors);
        }

        var early = new List<Rule>();
        var service = For<IAnalyzerConfigurationService>((_, args) =>
        {
            early.Add((Rule)args![0]!);
            return null;
        });
        Connect(service, true);
        new SuperInitializeAnalyzerRule().Initialize(service);
        var stored = early.Single(r => r.Id == "SUPER-006");
        Assert.True(Inspect(stored, project).HasErrors);
        Connect(service, false);
        Assert.False(Inspect(stored, project).HasErrors);
    }

    [Fact]
    public void EditorRegistrationWorksWithoutAnAnalyzer()
    {
        var settings = new StubSettingsService();
        var api = For<IWorkflowDesignApi>((name, _) => name == "get_Settings"
            ? settings : throw new NotSupportedException(name));
        new SuperExtensionsDesignRegistration().Initialize(api);
        Assert.Single(settings.Categories);
    }

    [Theory]
    [InlineData("System.Activities.Statements.While", true)]
    [InlineData("System.Activities.Statements.DoWhile", true)]
    [InlineData("UiPath.Core.Activities.InterruptibleWhile", true)]
    [InlineData("UiPath.Core.Activities.InterruptibleDoWhile", true)]
    [InlineData("System.Activities.Statements.ParallelForEach`1[[System.String, System.Private.CoreLib]]", true)]
    [InlineData("UiPath.Core.Activities.ForEach`1, UiPath.System.Activities", true)]
    [InlineData("UiPath.Core.Activities.ForEachRow", true)]
    [InlineData("UiPath.Core.Activities.RepeatNumberOfTimesX", true)]
    [InlineData("Other.While", false)]
    [InlineData("UiPath.Core.Activities.CommentOut", false)]
    public void InitializationInNestedLoops(string type, bool review)
    {
        var children = new List<IActivityModel>();
        var root = Node(type, children);
        children.Add(root); // Also verify cycle safety and a repeated edge.
        var init = Node("Super.Extensions.SuperInitialize", []);
        children.Add(Node("System.Activities.Statements.Sequence", [init, init]));
        var workflow = For<IWorkflowModel>((_, _) => root);
        var rule = AllRules().OfType<Rule<IWorkflowModel>>().Single(r => r.Id == "SUPER-002");
        Assert.Equal(review, rule.Inspect(workflow, rule).HasErrors);

        static IActivityModel Node(string name, IReadOnlyCollection<IActivityModel> children) =>
            For<IActivityModel>((member, _) => member switch
            {
                "get_Type" => name,
                "get_Children" => children,
                _ => throw new NotSupportedException(member)
            });
    }

    [Fact]
    public void DisabledContentDoesNotAffectAnyOfTheWorkflowChecks()
    {
        var project = Project(false, "DisabledCoverage");
        foreach (var rule in AllRules(service => Connect(service, false)).OfType<Rule<IWorkflowModel>>())
            Assert.False(Inspect(rule, project).HasErrors, rule.Id);
    }

    [Fact]
    public void PersistenceFlagWarnsOnceOnTheEntryAndNotOnAnOrdinaryChild()
    {
        var project = Project(false, persistence: true);
        var rule = AllRules().OfType<Rule<IWorkflowModel>>().Single(r => r.Id == "SUPER-004");
        Assert.True(Inspect(rule, project).HasErrors);
        Assert.False(rule.Inspect(project.Workflows.Last(), rule).HasErrors);
    }

    [Theory]
    [InlineData("Delay.ResumeAfterDelay", true)]
    [InlineData("ExternalTask.WaitForExternalTaskAndResume", true)]
    [InlineData("FormTask.WaitForFormTaskAndResume", true)]
    [InlineData("UserAction.WaitForUserActionAndResume", true)]
    [InlineData("Job.WaitForJobAndResume", true)]
    [InlineData("Queue.WaitForQueueItemAndResume", true)]
    [InlineData("Job.StartJobAndGetReference", false)]
    public void RecognizesSuspensionInAChildWithoutAProjectFlag(string type, bool review)
    {
        var root = For<IActivityModel>((member, _) => member switch
        {
            "get_Type" => $"UiPath.Persistence.Activities.{type}, UiPath.Persistence.Activities",
            "get_Children" => Array.Empty<IActivityModel>(),
            _ => throw new NotSupportedException(member)
        });
        var child = For<IWorkflowModel>((member, _) => member == "get_Root" ? root : null);
        var rule = AllRules().OfType<Rule<IWorkflowModel>>().Single(r => r.Id == "SUPER-004");
        Assert.Equal(review, rule.Inspect(child, rule).HasErrors);
    }

    private static InspectionResult Inspect(Rule rule, IProjectModel project) => rule switch
    {
        Rule<IWorkflowModel> file => file.Inspect(project.Workflows.First(), file),
        Rule<IProjectModel> all => all.Inspect(project, all),
        _ => throw new ArgumentOutOfRangeException(nameof(rule))
    };

    private static void Connect(IAnalyzerConfigurationService service, bool literal)
    {
        var settings = For<IActivitiesSettingsService>((member, args) =>
        {
            if (member != "TryGetValue") return null;
            object? value = args![0] switch
            {
                "Super.AppInsights.InstrumentationKey" => literal ? Marker : "asset:Route",
                "Super.AppInsights.CaptureArguments" => true,
                SuperExtensionsSettingKeys.RedactionPolicy => """{"allowListOnly":true}""",
                _ => null
            };
            args[1] = value;
            return value != null;
        });
        var api = For<IWorkflowDesignApi>((member, _) => member switch
        {
            "get_Settings" => settings,
            "get_WorkflowAnalyzerConfigService" => service,
            _ => throw new NotSupportedException(member)
        });
        new SuperExtensionsDesignRegistration().Initialize(api);
    }

    private static IProjectModel Project(bool review, string? main = null, bool persistence = false)
    {
        var workflows = new List<IWorkflowModel>();
        var project = For<IProjectModel>((member, _) => member switch
        {
            "get_Workflows" => workflows,
            "get_SupportsPersistence" => persistence,
            "get_EntryPointName" => "Main.xaml",
            "get_EntryPoints" => review ? new[] { "Entry.cs" } : Array.Empty<string>(),
            "get_TestCases" => Array.Empty<string>(),
            "get_Directory" or "get_ProjectFilePath" => null,
            _ => throw new NotSupportedException(member)
        });
        Add("Main.xaml", main ?? (review ? "Review" : "Covered"));
        Add("Child.xaml", review ? "Late" : "First");
        return project;

        void Add(string path, string fixture)
        {
            var xml = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "AnalyzerFixtures", fixture + ".xaml"));
            var root = Model(xml.Root!.Elements().Single());
            workflows.Add(For<IWorkflowModel>((member, _) => member switch
            {
                "get_RelativePath" => path,
                "get_Root" => root,
                "get_Project" => project,
                _ => throw new NotSupportedException(member)
            }));
        }
    }

    // Mirror the Studio models observed with UiPath CLI 1.208.0 and System Activities 26.10.2.
    private static IActivityModel Model(XElement element)
    {
        string type = element.Name.NamespaceName switch
        {
            "http://schemas.uipath.com/workflow/activities" => "UiPath.Core.Activities.",
            "clr-namespace:Super.Extensions;assembly=Super.Extensions" => "Super.Extensions.",
            _ => "System.Activities.Statements."
        };
        var children = element.Elements().Where(e => !e.Name.LocalName.Contains('.'))
            .Concat(element.Elements().Where(e => e.Name.LocalName.EndsWith(".Body", StringComparison.Ordinal)).Elements())
            .Select(Model).ToArray();
        var properties = new List<IPropertyModel>();
        if (element.Attribute("UnSafe") is { } isolated)
            properties.Add(For<IPropertyModel>((name, _) => name == "get_DisplayName" ? "Isolated" : isolated.Value));
        var arguments = new List<IArgumentModel>();
        if (element.Attribute("WorkflowFileName") is { } file) Argument("Workflow file name", file.Value);
        foreach (var item in element.Elements().Where(e => e.Name.LocalName.EndsWith(".ItemInformation")).Elements())
            Argument(item.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))!.Value, item.Value);
        return For<IActivityModel>((name, _) => name switch
        {
            "get_Type" => type + element.Name.LocalName,
            "get_DisplayName" => (string?)element.Attribute("DisplayName") ?? element.Name.LocalName,
            "get_Children" => children,
            "get_Properties" => properties,
            "get_Arguments" => arguments,
            "get_InternalArguments" => Array.Empty<IArgumentModel>(),
            "get_InternalProperties" => Array.Empty<IPropertyModel>(),
            _ => throw new NotSupportedException(name)
        });

        void Argument(string key, string value) =>
            arguments.Add(For<IArgumentModel>((member, _) => member switch
            {
                "get_DisplayName" => key,
                "get_Direction" => ArgumentDirection.In,
                "get_HasLiteralExpression" => true,
                "get_DefinedExpression" => $"\"{value}\"",
                _ => throw new NotSupportedException(member)
            }));
    }
}

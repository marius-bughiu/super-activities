using System.Activities.Statements;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SuperInitializeAnalyzerTests
{
    [Fact]
    public void ReferencedPolicyAndGovernanceGuideMatchRegisteredRules()
    {
        var ids = Enumerable.Range(1, 9).Select(number => $"SUPER-{number:000}").ToArray();
        var rules = AllRules();
        Assert.All(rules, rule => Assert.True(rule.DefaultIsEnabled, rule.Id));
        var registered = rules.ToDictionary(rule => rule.Id, rule => rule.DefaultErrorLevel.ToString());
        Assert.Equal(ids, registered.Keys.Order());

        var docs = Path.Combine(AppContext.BaseDirectory, "docs");
        var documented = File.ReadLines(Path.Combine(docs, "governance.md"))
            .Where(line => line.StartsWith("| SUPER-", StringComparison.Ordinal))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .ToDictionary(cells => cells[1], cells => cells[2]);
        Assert.Equal(ids, documented.Keys.Order());

        using var policy = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(docs, "RuleConfig.json")));
        var configured = policy.RootElement.GetProperty("Rules").EnumerateArray()
            .ToDictionary(rule => rule.GetProperty("Id").GetString()!);
        Assert.Equal(ids.Append("ST-USG-027").Order(), configured.Keys.Order());
        Assert.All(configured.Values, rule => Assert.True(rule.GetProperty("IsEnabled").GetBoolean()));
        foreach (var id in ids)
        {
            Assert.Equal(registered[id], documented[id]);
            Assert.Equal(registered[id], configured[id].GetProperty("ErrorLevel").GetString());
            Assert.Empty(configured[id].GetProperty("Parameters").EnumerateArray());
        }

        var required = configured["ST-USG-027"];
        Assert.Equal("Error", required.GetProperty("ErrorLevel").GetString());
        var parameter = Assert.Single(required.GetProperty("Parameters").EnumerateArray());
        Assert.Equal("RequiredPackages", parameter.GetProperty("Name").GetString());
        Assert.Equal("M.Super.Extensions", parameter.GetProperty("Value").GetString());
    }

    [Fact]
    public void RegistersAWorkflowRuleAndReportsTheMissingActivity()
    {
        var rule = RegisteredRule();
        Assert.Equal("SUPER-001", rule.Id);
        Assert.Equal(TraceLevel.Error, rule.DefaultErrorLevel);
        Assert.Contains("Super Initialize", rule.RecommendationMessage);

        // Studio can override the default severity when it runs the rule.
        rule.ErrorLevel = TraceLevel.Warning;
        var workflow = Workflow("Main.xaml", Project("Main.xaml"), Activity<Sequence>(Activity<WriteLine>()));
        var result = rule.Inspect(workflow, rule);
        Assert.True(result.HasErrors);
        Assert.Equal(TraceLevel.Warning, result.ErrorLevel);
        Assert.Contains("Super Initialize", Assert.Single(result.Messages));
        Assert.Contains("Super Initialize", result.RecommendationMessage);
    }

    [Theory]
    [InlineData("Main.xaml")]
    [InlineData("Jobs/Invoice.xaml")]
    [InlineData("Jobs/Refund.xaml")]
    public void ChecksEveryDeclaredEntryPoint(string path)
    {
        var rule = RegisteredRule();
        var project = Project("Main.xaml", "Jobs/Invoice.xaml", "Jobs/Refund.xaml");
        var missing = Workflow(path, project, Activity<Sequence>(Activity<WriteLine>()));
        var initialized = Workflow(path, project, Activity<Sequence>(Activity<SuperInitialize>(), Activity<WriteLine>()));

        Assert.True(rule.Inspect(missing, rule).HasErrors);
        Assert.False(rule.Inspect(initialized, rule).HasErrors);
    }

    [Fact]
    public void SkipsChildWorkflowsAndFilesOutsideAProject()
    {
        var rule = RegisteredRule();
        var root = Activity<Sequence>(Activity<WriteLine>());
        var child = Workflow("Shared/Child.xaml", Project("Main.xaml", "Jobs/Invoice.xaml"), root);
        var standalone = Workflow("Main.xaml", null, root);

        Assert.False(rule.Inspect(child, rule).HasErrors);
        Assert.False(rule.Inspect(standalone, rule).HasErrors);
    }

    [Fact]
    public void EntryPointWithoutARootStillNeedsInitialization()
    {
        var rule = RegisteredRule();
        var workflow = Workflow("Main.xaml", Project("Main.xaml"), null);
        Assert.True(rule.Inspect(workflow, rule).HasErrors);
    }

    [Theory]
    [InlineData("Super.Extensions.SuperInitialize, Super.Extensions, Version=2.0.0.0", true)]
    [InlineData("Super.Extensions.SuperInitialize, Other", false)]
    [InlineData("Other.SuperInitialize", false)]
    [InlineData("Super.Extensions.SuperInitializeLater", false)]
    [InlineData("SuperInitialize", false)]
    public void RequiresExactActivityIdentity(string type, bool expected) =>
        Assert.Equal(expected, SuperInitializeAnalyzerRule.IsSuperInitialize(type));

    private static IActivityModel Model(string type) => AnalyzerProxy.For<IActivityModel>((name, _) =>
        name == "get_Type" ? type : throw new NotSupportedException(name));

    [Theory]
    [InlineData("Super.Config.Activities.LoadConfiguration, Super.Config.Activities", true)]
    [InlineData("Super.Config.Activities.LoadConfiguration, Super.Config.Activities, Version=1.0.0.0", true)]
    [InlineData("Super.Config.Activities.LoadConfiguration", false)]
    [InlineData("Super.Config.Activities.LoadConfiguration, Other", false)]
    [InlineData("Other.LoadConfiguration, Super.Config.Activities", false)]
    [InlineData("Super.Config.Activities.LoadConfigurationLater, Super.Config.Activities", false)]
    public void ConfigurationExceptionRequiresTheExactActivityAndAssembly(string type, bool valid)
    {
        var root = Activity<Sequence>(Model(type), Activity<SuperInitialize>());
        var rule = RegisteredRule();
        Assert.Equal(!valid, rule.Inspect(Workflow("Main.xaml", Project("Main.xaml"), root), rule).HasErrors);
    }

    [Fact]
    public void OnlyOneEnabledConfigurationLoadMayPrecedeInitializationInTheEntrySequence()
    {
        var load = Model("Super.Config.Activities.LoadConfiguration, Super.Config.Activities");
        var disabled = Model("UiPath.Core.Activities.CommentOut");
        var init = Activity<SuperInitialize>();
        var rule = RegisteredRule();
        bool Fails(IActivityModel root) =>
            rule.Inspect(Workflow("Main.xaml", Project("Main.xaml"), root), rule).HasErrors;
        var entry = Activity<Sequence>(disabled, load, disabled, init, Activity<WriteLine>());
        Assert.False(Fails(entry));
        Assert.True(Fails(Activity<Sequence>(load)));
        Assert.True(Fails(Activity<Sequence>(load, disabled, load, init)));
        Assert.True(Fails(Activity<Sequence>(load, Activity<WriteLine>(), init)));
        Assert.True(Fails(Activity<Sequence>(Activity<WriteLine>(), load, init)));
        Assert.True(Fails(Activity<Sequence>(Activity<Sequence>(load), init)));

        var step = AnalyzerProxy.For<IFlowNodeModel>((name, _) => name switch
        {
            "get_Type" => typeof(FlowStep).FullName,
            "get_ChildActivity" => entry,
            _ => throw new NotSupportedException(name)
        });
        var state = AnalyzerProxy.For<IStateModel>((name, _) =>
            name == "get_Entry" ? entry : throw new NotSupportedException(name));
        Assert.False(Fails(AnalyzerProxy.For<IFlowchartModel>((name, _) =>
            name == "get_StartNode" ? step : throw new NotSupportedException(name))));
        Assert.False(Fails(AnalyzerProxy.For<IStateMachineModel>((name, _) =>
            name == "get_InitialState" ? state : throw new NotSupportedException(name))));
    }

    [Fact]
    public void FollowsOnlyUnambiguousEmptyOrDisabledSteps()
    {
        static IConnection Edge(Func<IFlowNodeModel> target) =>
            AnalyzerProxy.For<IConnection>((name, _) => name == "get_Node" ? target() : throw new NotSupportedException(name));
        static IFlowNodeModel Node(string type, IActivityModel? action, params IConnection[] edges) =>
            AnalyzerProxy.For<IFlowNodeModel>((name, _) => name switch
            {
                "get_Type" => type,
                "get_ChildActivity" => action,
                "get_OutConnections" => edges,
                _ => throw new NotSupportedException(name)
            });
        var rule = RegisteredRule();
        bool Fails(IFlowNodeModel? node)
        {
            var flow = AnalyzerProxy.For<IFlowchartModel>((name, _) =>
                name == "get_StartNode" ? node : throw new NotSupportedException(name));
            return rule.Inspect(Workflow("Main.xaml", Project("Main.xaml"), flow), rule).HasErrors;
        }

        var step = typeof(FlowStep).FullName!;
        var disabled = AnalyzerProxy.For<IActivityModel>((name, _) =>
            name == "get_Type" ? "UiPath.Core.Activities.CommentOut" : throw new NotSupportedException(name));
        var first = Edge(() => Node(step, Activity<SuperInitialize>()));
        Assert.False(Fails(Node(step, null, Edge(() => Node(step, disabled, first)))));
        Assert.True(Fails(Node(step, Activity<WriteLine>(), first)));
        Assert.True(Fails(Node(step, null, first, first)));
        Assert.True(Fails(Node(typeof(FlowDecision).FullName!, null, first)));
        Assert.True(Fails(null));
        IFlowNodeModel? cycle = null;
        cycle = Node(step, null, Edge(() => cycle!));
        Assert.True(Fails(cycle));
    }

    [Fact]
    public void UsesManifestPathsForMainOtherEntriesAndTestCases()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "project.json");
            File.WriteAllText(file, """
                {
                  "main": "Jobs\\Main.xaml",
                  "entryPoints": [{"filePath":"./Sub/Other.xaml"}, {"filePath":"Coded.cs"}, {}],
                  "designOptions":{"fileInfoCollection":[
                    {"fileName":"Tests/Case.xaml","testCaseId":"abc"},
                    {"fileName":"Template.xaml","templateType":"TestCase","testCaseId":"def"},
                    {"fileName":"Scratch.xaml"}
                  ]}
                }
                """);
            var project = Summary("Main.xaml", [], ["Suite/Run.xaml"], directory.FullName);
            var rule = RegisteredRule();
            bool Fails(string path) => rule.Inspect(Workflow(path, project, null), rule).HasErrors;
            Assert.True(Fails("Jobs/Main.xaml"));
            Assert.True(Fails(@"Sub\Other.xaml"));
            Assert.True(Fails(Path.Combine(directory.FullName, "Tests", "Case.xaml")));
            Assert.True(Fails("suite/a/../Run.xaml"));
            foreach (var child in new[] { "Main.xaml", "Other.xaml", "Other/Main.xaml", "Shared/Case.xaml",
                "Template.xaml", "Scratch.xaml", "../Jobs/Main.xaml", "Coded.cs" })
                Assert.False(Fails(child), child);

            var coded = RegisteredRules().Coded;
            Assert.Contains("Coded.cs", Assert.Single(coded.Inspect(project, coded).Messages));
            File.WriteAllText(file, "{");
            Assert.True(Fails("Main.xaml"));
            Assert.False(Fails("Jobs/Main.xaml"));
            Assert.False(coded.Inspect(project, coded).HasErrors);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void CodedEntriesAreInformationalAndDeduplicatedAcrossProjectAndTests()
    {
        var rule = RegisteredRules().Coded;
        Assert.Equal("SUPER-007", rule.Id);
        Assert.Equal(TraceLevel.Info, rule.DefaultErrorLevel);
        var project = Summary("Main.cs", ["Main.cs", "Child.xaml"], ["Tests/Code.cs"]);
        rule.ErrorLevel = TraceLevel.Info;
        var result = rule.Inspect(project, rule);
        Assert.True(result.HasErrors);
        Assert.Equal(TraceLevel.Info, result.ErrorLevel);
        Assert.Collection(result.Messages, m => Assert.Contains("Main.cs", m), m => Assert.Contains("Tests/Code.cs", m));
        rule.ErrorLevel = TraceLevel.Warning;
        Assert.Equal(TraceLevel.Warning, rule.Inspect(project, rule).ErrorLevel);
    }

    private static Rule<IWorkflowModel> RegisteredRule() => RegisteredRules().Workflow;

    private static (Rule<IWorkflowModel> Workflow, Rule<IProjectModel> Coded) RegisteredRules()
    {
        var rules = AllRules();
        return (Assert.Single(rules.OfType<Rule<IWorkflowModel>>(), rule => rule.Id == "SUPER-001"),
            Assert.Single(rules.OfType<Rule<IProjectModel>>(), rule => rule.Id == "SUPER-007"));
    }

    // Capture the callbacks installed by the public entry point, just as Studio does.
    internal static IReadOnlyList<Rule> AllRules(Action<IAnalyzerConfigurationService>? setup = null)
    {
        var rules = new List<Rule>();
        var service = AnalyzerProxy.For<IAnalyzerConfigurationService>((name, args) =>
        {
            Assert.Equal(nameof(IAnalyzerConfigurationService.AddRule), name);
            rules.Add(Assert.IsAssignableFrom<Rule>(Assert.Single(args!)));
            return null;
        });
        new SuperInitializeAnalyzerRule().Initialize(service);
        setup?.Invoke(service);
        return rules;
    }

    private static IProjectModel Project(string main, params string[] entries) => Summary(main, entries, []);

    private static IProjectModel Summary(string main, string[] entries, string[] cases, string? directory = null) =>
        AnalyzerProxy.For<IProjectModel>((name, _) => name switch
        {
            "get_" + nameof(IProjectModel.EntryPointName) => main,
            "get_" + nameof(IProjectModel.EntryPoints) => entries,
            "get_" + nameof(IProjectModel.TestCases) => cases,
            "get_" + nameof(IProjectModel.Directory) => directory,
            "get_" + nameof(IProjectModel.ProjectFilePath) => "project.json",
            _ => throw new NotSupportedException(name)
        });

    private static IWorkflowModel Workflow(string path, IProjectModel? project, IActivityModel? root) =>
        AnalyzerProxy.For<IWorkflowModel>((name, _) => name switch
        {
            "get_" + nameof(IWorkflowModel.RelativePath) => path,
            "get_" + nameof(IWorkflowModel.Project) => project,
            "get_" + nameof(IWorkflowModel.Root) => root,
            _ => throw new NotSupportedException(name)
        });

    private static IActivityModel Activity<T>(params IActivityModel[] children) where T : System.Activities.Activity =>
        AnalyzerProxy.For<IActivityModel>((name, _) => name switch
        {
            "get_" + nameof(IActivityModel.Type) => typeof(T).FullName,
            "get_" + nameof(IActivityModel.Children) => children,
            _ => throw new NotSupportedException(name)
        });

    internal class AnalyzerProxy : DispatchProxy
    {
        private Func<string, object?[]?, object?> _invoke = null!;

        public static T For<T>(Func<string, object?[]?, object?> invoke) where T : class
        {
            var model = Create<T, AnalyzerProxy>();
            ((AnalyzerProxy)(object)model)._invoke = invoke;
            return model;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            _invoke(targetMethod!.Name, args);
    }
}

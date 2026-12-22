using System.Activities.Statements;
using System.Diagnostics;
using System.Reflection;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SuperInitializeAnalyzerTests
{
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

    // Capture the callback installed by the public entry point, just as Studio does.
    private static Rule<IWorkflowModel> RegisteredRule()
    {
        var rules = new List<Rule<IWorkflowModel>>();
        var service = AnalyzerProxy.For<IAnalyzerConfigurationService>((name, args) =>
        {
            Assert.Equal(nameof(IAnalyzerConfigurationService.AddRule), name);
            rules.Add(Assert.IsType<Rule<IWorkflowModel>>(Assert.Single(args!)));
            return null;
        });
        new SuperInitializeAnalyzerRule().Initialize(service);
        return Assert.Single(rules);
    }

    private static IProjectModel Project(string main, params string[] entries) =>
        AnalyzerProxy.For<IProjectModel>((name, _) => name switch
        {
            "get_" + nameof(IProjectModel.EntryPointName) => main,
            "get_" + nameof(IProjectModel.EntryPoints) => entries,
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

    private class AnalyzerProxy : DispatchProxy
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

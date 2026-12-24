using System.Diagnostics;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using static Super.Extensions.Tests.AnalyzerProxy;

namespace Super.Governance.Activities.Tests;

internal static class RuleRunner
{
    // Capture the rules through the public entry point, as Studio does.
    internal static IReadOnlyList<Rule> Rules()
    {
        var rules = new List<Rule>();
        new SecurityAnalyzerRules().Initialize(For<IAnalyzerConfigurationService>((member, args) =>
        {
            if (member != nameof(IAnalyzerConfigurationService.AddRule))
                throw new NotSupportedException(member);
            rules.Add((Rule)args![0]!);
            return null;
        }));
        return rules;
    }

    internal static InspectionResult Run(string id, IInspectionObject model, params (string Key, string? Value)[] parameters)
    {
        var rule = Rules().Single(rule => rule.Id == id);
        rule.ErrorLevel = TraceLevel.Error; // The level that the policy sets, not the default.
        foreach (var (key, value) in parameters)
            rule.Parameters[key].Value = value;
        return rule switch
        {
            Rule<IWorkflowModel> file => file.Inspect((IWorkflowModel)model, file),
            Rule<IProjectModel> project => project.Inspect((IProjectModel)model, project),
            _ => throw new NotSupportedException(rule.GetType().Name)
        };
    }

    internal static IProjectModel Project(string? directory = null, bool csharp = false, params IWorkflowModel[] workflows) =>
        For<IProjectModel>((member, _) => member switch
        {
            "get_Directory" => directory,
            "get_ProjectFilePath" => directory is null ? null : Path.Combine(directory, "project.json"),
            "get_ExpressionLanguage" => csharp ? "CSharp" : "VisualBasic",
            "get_Workflows" => workflows,
            _ => throw new NotSupportedException(member)
        });
}

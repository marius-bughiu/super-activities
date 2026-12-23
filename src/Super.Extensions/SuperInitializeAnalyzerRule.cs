using System.Diagnostics;
using Super.Shared;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;

namespace Super.Extensions;

/// <summary>Checks the first executable step of XAML entry points and reports coded entry points separately.</summary>
public sealed class SuperInitializeAnalyzerRule : IRegisterAnalyzerConfiguration
{
    private const string Recommendation =
        "Place Super Initialize first in the entry sequence, the flowchart start step or the initial state's Entry. " +
        "Earlier activities run before monitoring attaches.";
    private const string CodedRecommendation =
        "Review telemetry for coded entry points separately. Super Initialize observes XAML workflows.";

    /// <summary>Registers the XAML placement and coded entry point checks.</summary>
    public void Initialize(IAnalyzerConfigurationService service)
    {
        service.AddRule(new Rule<IWorkflowModel>("Super Initialize must run first", "SUPER-001", Inspect)
        {
            DefaultErrorLevel = TraceLevel.Error,
            RecommendationMessage = Recommendation,
        });

        // A coded file has no IWorkflowModel and no place to add a XAML activity.
        service.AddRule(new Rule<IProjectModel>("Review coded entry points", "SUPER-007", InspectCoded)
        {
            DefaultErrorLevel = TraceLevel.Info,
            RecommendationMessage = CodedRecommendation,
        });
    }

    internal static InspectionResult Inspect(IWorkflowModel workflow, Rule rule)
    {
        if (!IsEntryPoint(workflow) || StartsWithInitialization(workflow.Root))
            return new InspectionResult();

        var result = new InspectionResult
        {
            HasErrors = true,
            ErrorLevel = rule.ErrorLevel,
            RecommendationMessage = Recommendation,
        };
        result.Messages.Add("Super Initialize is missing or is not the first executable activity in this entry point.");
        return result;
    }

    private static InspectionResult InspectCoded(IProjectModel project, Rule rule)
    {
        var result = new InspectionResult { ErrorLevel = rule.ErrorLevel, RecommendationMessage = CodedRecommendation };
        foreach (var path in ProjectEntryPoints.Read(project).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
            result.HasErrors = true;
            result.Messages.Add($"Coded entry point '{path}' runs outside XAML activity tracking.");
        }
        return result;
    }

    private static bool IsEntryPoint(IWorkflowModel workflow) =>
        workflow.Project is { } project && ProjectEntryPoints.Includes(project, workflow.RelativePath);

    // Only the start step or initial state is guaranteed to run. Recursively searching Children
    // would also accept disconnected nodes, disabled activities and branches that are never taken.
    private static bool StartsWithInitialization(IActivityModel? root)
    {
        var start = root switch
        {
            IFlowchartModel flow => Placement.FlowAction<IFlowNodeModel, IActivityModel>(
                flow.StartNode, node => node.Type, node => node.ChildActivity, activity => activity.Type,
                node => node.OutConnections is { Count: 1 } outgoing ? outgoing.First().Node : null),
            IStateMachineModel machine => machine.InitialState?.Entry,
            _ => root
        };
        var first = Placement.First(start, activity => activity.Type, activity => activity.Children);
        return IsSuperInitialize(first?.Type);
    }

    internal static bool IsSuperInitialize(string? activityType) => Placement.IsSuperInitialize(activityType);
}

using System.Activities.Statements;
using System.Diagnostics;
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
            IFlowchartModel flow => FirstFlowAction(flow.StartNode),
            IStateMachineModel machine => machine.InitialState?.Entry,
            _ => root
        };
        if (TypeName(start?.Type) == typeof(Sequence).FullName)
            start = start!.Children?.FirstOrDefault(child => !IsDisabled(child));

        return IsSuperInitialize(start?.Type);
    }

    private static IActivityModel? FirstFlowAction(IFlowNodeModel? node)
    {
        var visited = new HashSet<IFlowNodeModel>(ReferenceEqualityComparer.Instance);
        while (node != null && visited.Add(node) && TypeName(node.Type) == typeof(FlowStep).FullName)
        {
            if (node.ChildActivity is { } action && !IsDisabled(action)) return action;
            // An empty or disabled step can only be skipped on an unambiguous path.
            if (node.OutConnections is not { Count: 1 } outgoing) break;
            node = outgoing.First().Node;
        }
        return null;
    }

    private static bool IsDisabled(IActivityModel activity) =>
        TypeName(activity.Type) == "UiPath.Core.Activities.CommentOut";

    // Studio supplies AssemblyQualifiedName. A simple CLR full name is also sufficient.
    private static string? TypeName(string? type) => type?.Split(',', 2)[0].Trim();

    internal static bool IsSuperInitialize(string? activityType)
    {
        if (activityType == null) return false;
        var parts = activityType.Split(',', 3, StringSplitOptions.TrimEntries);
        return parts[0] == typeof(SuperInitialize).FullName &&
            (parts.Length == 1 || string.Equals(parts[1], typeof(SuperInitialize).Assembly.GetName().Name,
                StringComparison.OrdinalIgnoreCase));
    }
}

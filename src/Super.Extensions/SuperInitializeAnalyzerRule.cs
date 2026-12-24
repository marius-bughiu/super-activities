using System.Diagnostics;
using Super.Shared;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;

namespace Super.Extensions;

/// <summary>Registers Workflow Analyzer rules for initialization, telemetry coverage and project settings.</summary>
public sealed class SuperInitializeAnalyzerRule : IRegisterAnalyzerConfiguration
{
    private const string Recommendation =
        "Place Super Initialize first in the entry sequence, the flowchart start step or the initial state's Entry. " +
        "Only one Load Configuration may run immediately before it in the same Sequence.";
    private const string CodedRecommendation =
        "Super Initialize observes XAML workflows only. Add the SuperCode adapter from docs/coded-workflows.md once per project.";

    /// <summary>Registers SUPER-001 through SUPER-009 with the host's Workflow Analyzer.</summary>
    public void Initialize(IAnalyzerConfigurationService service)
    {
        service.AddRule(new Rule<IWorkflowModel>("Super Initialize must run first", "SUPER-001", Inspect)
        {
            DefaultErrorLevel = TraceLevel.Error,
            RecommendationMessage = Recommendation,
        });

        Add<IWorkflowModel>("SUPER-002", TraceLevel.Warning,
            "Super Initialize appears more than once or inside a loop.",
            "Keep one call at the start of the workflow, outside loops.", RedundantInitialization);
        Add<IProjectModel>("SUPER-003", TraceLevel.Warning,
            "An isolated workflow or child process has no verified initialization.",
            "Check the target workflow or deployed process. Place Super Initialize first in each separate run, or pass a trace context to in_TraceParent of an isolated workflow file that contains an activity of a package that uses Super Extensions, such as Super Scope.",
            AnalyzerHandoffs.HasUncoveredTarget);
        Add<IWorkflowModel>("SUPER-004", TraceLevel.Warning,
            "Workflow tracking can stop when persisted work resumes.",
            "Super attaches again when it finds its own saved marker. Verify tracking on the resuming Robot.",
            MayResume);
        Add<IWorkflowModel>("SUPER-005", TraceLevel.Warning,
            "Argument capture has no visible allow-list or this workflow handles private data.",
            "Review capture settings and allow only the arguments needed. Exclude private and credential activities.",
            workflow => AnalyzerSettings.CaptureNeedsReview(AnalyzerSettings.For(service),
                () => AnalyzerModels.Active(workflow).Any(AnalyzerSettings.IsSensitive)));
        Add<IProjectModel>("SUPER-006", TraceLevel.Warning,
            "Project Settings contain a literal Super connection or credential value.",
            "Replace the saved value with a supported asset reference and review copies of the project.",
            _ => AnalyzerSettings.HasStoredValue(AnalyzerSettings.For(service)));

        // A coded file has no IWorkflowModel and no place to add a XAML activity.
        service.AddRule(new Rule<IProjectModel>("Review coded entry points", "SUPER-007", InspectCoded)
        {
            DefaultErrorLevel = TraceLevel.Info,
            RecommendationMessage = CodedRecommendation,
        });
        Add<IWorkflowModel>("SUPER-008", TraceLevel.Info,
            "A queue or job handoff has no visible trace context.",
            "Run Inject Trace Context on the dictionary of this queue item or job, with Keys set to Job arguments for a job. You can also " +
            "pass the output of Get Trace Context as traceparent or in_TraceParent. In the performer, use Link Trace From Item. " +
            "Check dictionaries that are built at run time.",
            AnalyzerHandoffs.MissingTrace);
        Add<IWorkflowModel>("SUPER-009", TraceLevel.Info,
            "Multiple activities in this workflow share a display name.",
            "Use distinct names so a reader can identify each step in telemetry.", RepeatedName);

        void Add<T>(string id, TraceLevel level, string message, string recommendation, Func<T, bool> matches)
            where T : class, IInspectionObject
        {
            service.AddRule(new Rule<T>(message, id, (model, rule) =>
            {
                if (!matches(model)) return new InspectionResult();
                var result = new InspectionResult
                {
                    HasErrors = true,
                    ErrorLevel = rule.ErrorLevel,
                    RecommendationMessage = recommendation
                };
                result.Messages.Add(message);
                return result;
            }) { DefaultErrorLevel = level, RecommendationMessage = recommendation });
        }
    }

    private static bool RedundantInitialization(IWorkflowModel workflow)
    {
        bool seen = false;
        foreach (var (activity, inLoop) in AnalyzerModels.Walk(workflow))
        {
            if (!IsSuperInitialize(activity.Type)) continue;
            if (seen || inLoop) return true;
            seen = true;
        }
        return false;
    }

    private static bool RepeatedName(IWorkflowModel workflow)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var activity in AnalyzerModels.Active(workflow))
            if (!string.IsNullOrWhiteSpace(activity.DisplayName) && !names.Add(activity.DisplayName)) return true;
        return false;
    }

    private static bool MayResume(IWorkflowModel workflow) =>
        (workflow.Project?.SupportsPersistence == true && IsEntryPoint(workflow)) ||
        AnalyzerModels.Active(workflow).Any(activity => AnalyzerModels.TypeName(activity) is
            "System.Activities.Statements.Persist" or
            "UiPath.Persistence.Activities.Delay.ResumeAfterDelay" or
            "UiPath.Persistence.Activities.ExternalTask.WaitForExternalTaskAndResume" or
            "UiPath.Persistence.Activities.UserAction.WaitForUserActionAndResume" or
            "UiPath.Persistence.Activities.Job.WaitForJobAndResume" or
            "UiPath.Persistence.Activities.Queue.WaitForQueueItemAndResume" or
            "UiPath.Persistence.Activities.FormTask.WaitForFormTaskAndResume");

    internal static InspectionResult Inspect(IWorkflowModel workflow, Rule rule)
    {
        if (!IsEntryPoint(workflow) || StartsWithInitialization(workflow))
            return new InspectionResult();

        var result = new InspectionResult
        {
            HasErrors = true,
            ErrorLevel = rule.ErrorLevel,
            RecommendationMessage = Recommendation,
        };
        result.Messages.Add("Place Super Initialize first or immediately after Load Configuration in the entry sequence.");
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
    internal static bool StartsWithInitialization(IWorkflowModel workflow)
    {
        var start = workflow.Root switch
        {
            IFlowchartModel flow => Placement.FlowAction<IFlowNodeModel, IActivityModel>(
                flow.StartNode, node => node.Type, node => node.ChildActivity, activity => activity.Type,
                node => node.OutConnections is { Count: 1 } outgoing ? outgoing.First().Node : null),
            IStateMachineModel machine => machine.InitialState?.Entry,
            var root => root
        };
        var position = Placement.Initialization(start, activity => activity.Type, activity => activity.Children);
        return IsSuperInitialize(position.Candidate?.Type);
    }

    internal static bool IsSuperInitialize(string? activityType) => Placement.IsSuperInitialize(activityType);
}

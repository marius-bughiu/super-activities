using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Extensions;

internal static class AnalyzerHandoffs
{
    // An external process name, even with an explicit entry point, cannot
    // identify a deployed package version in the current Studio model.
    private static bool LaunchesProcess(string type) => type is
        "UiPath.Core.Activities.InvokeProcess" or "UiPath.Core.Activities.BeginProcess" or
        "UiPath.Core.Activities.StartJob" or "UiPath.Activities.System.Jobs.RunJob" or
        "UiPath.Persistence.Activities.Job.StartJobAndGetReference";

    internal static bool HasUncoveredTarget(IProjectModel project)
    {
        var workflows = project.Workflows ?? Array.Empty<IWorkflowModel>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var workflow in workflows)
        foreach (var activity in AnalyzerModels.Active(workflow))
        {
            string type = AnalyzerModels.TypeName(activity);
            if (LaunchesProcess(type)) return true;
            if (type != "UiPath.Core.Activities.InvokeWorkflowFile" ||
                AnalyzerModels.LiteralBoolean(activity, "Isolated") != true) continue;

            var path = ManifestEntries.Relative(WorkflowFileName(activity), project.Directory);
            if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) return true;
            targets.Add(path);
        }
        if (targets.Count == 0) return false;

        // WorkflowFileName is relative to the project, even in a nested caller.
        // Check each target once, without following calls or opening arbitrary paths.
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var workflow in workflows)
        {
            string path = ManifestEntries.Relative(workflow.RelativePath, project.Directory);
            if (!targets.Contains(path)) continue;
            if (!covered.Add(path) || !SuperInitializeAnalyzerRule.StartsWithInitialization(workflow)) return true;
        }
        return covered.Count != targets.Count;
    }

    private static string? WorkflowFileName(IActivityModel activity)
    {
        string? path = null;
        foreach (var member in AnalyzerModels.Members(activity))
        {
            if (!string.Equals(member.DisplayName, "Workflow file name", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(member.DisplayName, "WorkflowFileName", StringComparison.OrdinalIgnoreCase)) continue;
            // Studio presents a Literal<string> in double quotes. Never resolve a
            // variable, concatenate paths or evaluate workflow expressions here.
            if (path != null || member.HasLiteralExpression == false ||
                member.DefinedExpression is not { Length: > 0 } text) return null;
            if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') path = text[1..^1];
            else if (member.HasLiteralExpression == true) path = text;
            else return null;
            if (path.Contains('"')) return null;
        }
        return path;
    }

    internal static bool MissingTrace(IWorkflowModel workflow)
    {
        var activities = AnalyzerModels.Active(workflow).ToArray();
        var injected = activities.Where(static item => AnalyzerModels.TypeName(item) == "Super.Extensions.InjectTraceContext")
            .SelectMany(static item => AnalyzerModels.Members(item).OfType<IArgumentModel>()
                .Where(static member => string.Equals(member.DisplayName, "Target", StringComparison.OrdinalIgnoreCase))
                .Select(Expression).OfType<string>().SelectMany(text => Receivers(item).Select(isProcess => (text, isProcess))))
            .ToHashSet();
        // The same variable on both activities is evidence, with the names that the receiver looks for.
        // The order of the steps stays with the reviewer.
        return activities.Any(item => MissingTrace(item) &&
            !AnalyzerModels.Members(item).OfType<IArgumentModel>().Any(member => TakesDictionary(item, member) &&
                member.Direction != ArgumentDirection.Out && Expression(member) is { } text &&
                injected.Contains((text, LaunchesProcess(AnalyzerModels.TypeName(item))))));
    }

    // Who finds the names that this step adds: a started process, a reader of queue items or, if the model
    // shows an unknown value, perhaps both.
    private static bool[] Receivers(IActivityModel inject)
    {
        var keys = AnalyzerModels.Members(inject).FirstOrDefault(static member =>
            string.Equals(member.DisplayName, nameof(InjectTraceContext.Keys), StringComparison.OrdinalIgnoreCase));
        string value = keys?.DefinedExpression?.Trim().Trim('"') ?? "";
        if (value.Length == 0) return [false];
        return Enum.TryParse<TraceContextKeys>(value[(value.LastIndexOf('.') + 1)..].Replace(" ", ""), true, out var names) &&
            Enum.IsDefined(names) ? [names == TraceContextKeys.JobArguments] : [false, true];
    }

    // The input for a whole dictionary, by its property name or its English label. One entry of a static
    // dictionary has the name of a process argument or queue item value. The receiver does not look inside that.
    private static bool TakesDictionary(IActivityModel activity, IArgumentModel member) =>
        member.DisplayName?.Replace(" ", "").ToUpperInvariant() switch
        {
            "ARGUMENTSVARIABLE" or "ITEMCOLLECTION" or "ITEMINFORMATIONCOLLECTION" => true,
            "INPUT" => AnalyzerModels.TypeName(activity) == "UiPath.Activities.System.Jobs.RunJob",
            _ => false
        };

    // The expression text without a value that means nothing was supplied.
    private static string? Expression(IArgumentModel member) => member.DefinedExpression?.Trim() is { } text &&
        !string.IsNullOrWhiteSpace(text.Trim('"')) && !text.Equals("Nothing", StringComparison.OrdinalIgnoreCase) &&
        !text.Equals("null", StringComparison.OrdinalIgnoreCase) ? text : null;

    internal static bool MissingTrace(IActivityModel activity)
    {
        string type = AnalyzerModels.TypeName(activity);
        if (!LaunchesProcess(type) && type is not ("UiPath.Core.Activities.AddQueueItem" or
            "UiPath.Core.Activities.AddTransactionItem" or "UiPath.Core.Activities.BulkAddQueueItems" or
            "UiPath.Persistence.Activities.Queue.AddQueueItemAndGetReference")) return false;

        // Studio flattens static queue and process dictionaries into named
        // arguments. An opaque dictionary variable gives no evidence of a key.
        return !AnalyzerModels.Members(activity).OfType<IArgumentModel>().Any(HasTraceParent);
    }

    private static bool HasTraceParent(IArgumentModel member)
    {
        if (!string.Equals(member.DisplayName, "traceparent", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(member.DisplayName, "in_TraceParent", StringComparison.OrdinalIgnoreCase)) return false;
        return member.Direction != ArgumentDirection.Out && Expression(member) != null;
    }
}

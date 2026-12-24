using UiPath.Studio.Analyzer.Models;

namespace Super.Shared;

// Source-linked by packages with Studio analyzer rules. No workflow execution,
// expression evaluation or package loading is needed to inspect this model.
internal static class AnalyzerModels
{
    internal static string TypeName(IActivityModel activity) =>
        (Placement.TypeName(activity.Type) ?? "").Split('[', 2)[0];

    internal static IEnumerable<IMemberModel> Members(IActivityModel activity) =>
        (activity.Properties ?? []).Cast<IMemberModel>().Concat(activity.InternalProperties ?? [])
            .Concat(activity.Arguments ?? []).Concat(activity.InternalArguments ?? []);

    internal static bool? LiteralBoolean(IActivityModel activity, string name)
    {
        foreach (var member in Members(activity))
        {
            if (!string.Equals(member.DisplayName, name, StringComparison.OrdinalIgnoreCase)) continue;
            var text = member.DefinedExpression?.Trim();
            if (text is { Length: >= 2 } && text[0] == '"' && text[^1] == '"') text = text[1..^1];
            if (bool.TryParse(text, out bool value)) return value;
        }
        return null;
    }

    internal static IEnumerable<IActivityModel> Active(IWorkflowModel workflow) =>
        Walk(workflow).Select(step => step.Activity);

    // Content of Comment Out never runs, but the published package still contains it.
    internal static IEnumerable<(IActivityModel Activity, bool InLoop)> Walk(IWorkflowModel workflow, bool disabled = false)
    {
        if (workflow.Root is not { } root) yield break;
        var seen = new HashSet<IActivityModel>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(IActivityModel Activity, bool InLoop)>();
        pending.Push((root, false));
        while (pending.TryPop(out var step))
        {
            var activity = step.Activity;
            if (!seen.Add(activity) || !disabled && Placement.IsDisabled(activity.Type)) continue;
            yield return step;
            bool loop = step.InLoop || TypeName(activity) is
                "System.Activities.Statements.While" or "System.Activities.Statements.DoWhile" or
                "UiPath.Core.Activities.InterruptibleWhile" or "UiPath.Core.Activities.InterruptibleDoWhile" or
                "System.Activities.Statements.ForEach`1" or "System.Activities.Statements.ParallelForEach`1" or
                "UiPath.Core.Activities.ForEach`1" or "UiPath.Core.Activities.ForEachRow" or
                "UiPath.Core.Activities.RepeatNumberOfTimesX";
            foreach (var child in activity.Children ?? [])
                if (child != null) pending.Push((child, loop));
        }
    }
}

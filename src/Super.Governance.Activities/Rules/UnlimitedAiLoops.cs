using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-AI-007. An AI step in a loop that ends only when a condition becomes true, without a limit on calls, time or budget.
internal static class UnlimitedAiLoops
{
    private static readonly string[] Loops =
    [
        "System.Activities.Statements.While", "System.Activities.Statements.DoWhile",
        "UiPath.Core.Activities.InterruptibleWhile", "UiPath.Core.Activities.InterruptibleDoWhile",
    ];
    // Both stop the loop from outside or inside. Get AI Usage Summary reads the budget of the job.
    private const string Timeout = "UiPath.Core.Activities.TimeoutScope", Budget = "Super.Governance.Activities.GetAiUsageSummary";

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        var active = new HashSet<IActivityModel>(scan.Activities, ReferenceEqualityComparer.Instance);
        var pending = new Stack<(IActivityModel Activity, IActivityModel? Loop, bool Timed)>();
        if (scan.Workflow.Root is { } root)
            pending.Push((root, null, false));
        var seen = new HashSet<IActivityModel>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var step))
        {
            var (activity, loop, timed) = step;
            if (!active.Contains(activity) || !seen.Add(activity))
                continue;
            if (loop is not null && AiSteps.Kind(scan, activity) is not null)
                yield return new($"runs in the loop \"{loop.DisplayName}\", which has no limit on calls, time or AI budget.", activity);
            string type = AnalyzerModels.TypeName(activity);
            timed |= type == Timeout;
            // A limit of the inner loop does not limit the outer one.
            if (!timed && Loops.Contains(type) && !IsLimited(scan, activity))
                loop = activity;
            foreach (var child in activity.Children ?? [])
                if (child is not null)
                    pending.Push((child, loop, timed));
        }
    }

    // A maximum, a budget check in the loop, or a condition in the loop that reads a number or a time and so can count.
    private static bool IsLimited(WorkflowScan scan, IActivityModel loop)
    {
        if (WorkflowScan.Member(loop, "MaxIterations")?.Model.DefinedExpression is { } maximum
            && maximum.Trim() is not ("" or "0" or "-1" or "Nothing" or "null"))
            return true;
        var pending = new Stack<IActivityModel>([loop]);
        while (pending.TryPop(out var activity))
        {
            if (AnalyzerModels.TypeName(activity) == Budget
                || WorkflowScan.Members(activity).Any(member => Asks(activity, member) && Counts(scan.Read(activity, member.Model))))
                return true;
            foreach (var child in activity.Children ?? [])
                if (child is not null)
                    pending.Push(child);
        }
        return false;

        // The condition of a loop has no type in the model of some versions.
        bool Asks(IActivityModel activity, ActivityMember member) => WorkflowScan.SameName(member.Name, "Condition")
            || member.Model is IArgumentModel { Direction: ArgumentDirection.In } input && WorkflowScan.TypeName(input.Type) == "System.Boolean";
    }

    private static bool Counts(Expression condition) => Enumerable.Range(0, condition.Tokens.Count).Any(index => condition.At(index).IsNumber
        || condition.IsWord(index, "Count", "Length", "Now", "UtcNow", "Today", "Elapsed", "MoveNext", "HasRows")
        || condition.At(index) is { Kind: TokenKind.Word, Member: false } name && condition.TypeOf(name.Value) is { } type
            && type != "System.Boolean" && type.StartsWith("System.", StringComparison.Ordinal) && Vocabulary.Numbers.Contains(type["System.".Length..], csharp: true));
}

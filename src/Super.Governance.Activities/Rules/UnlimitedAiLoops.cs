using System.Collections.Immutable;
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
        var limited = new Dictionary<IActivityModel, bool>(ReferenceEqualityComparer.Instance);
        // Each activity with the loops around it that no Timeout Scope limits, the nearest first.
        var pending = new Stack<(IActivityModel Activity, ImmutableStack<IActivityModel> Loops, bool Timed)>();
        if (scan.Workflow.Root is { } root)
            pending.Push((root, ImmutableStack<IActivityModel>.Empty, false));
        var seen = new HashSet<IActivityModel>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var step))
        {
            var (activity, loops, timed) = step;
            if (!active.Contains(activity) || !seen.Add(activity))
                continue;
            // A limit of the inner loop does not limit the outer one.
            if (!loops.IsEmpty && AiSteps.Kind(scan, activity) is not null && loops.FirstOrDefault(loop => !IsLimited(loop)) is { } loop)
                yield return new($"runs in the loop \"{loop.DisplayName}\"" + (WorkflowScan.Member(loop, "Condition") is { } condition && !scan.CanRead(loop, condition.Model)
                    ? ". The rule cannot read the condition of the loop. Check that it limits the calls."
                    : ", which has no limit on calls, time or AI budget."), activity);
            string type = AnalyzerModels.TypeName(activity);
            timed |= type == Timeout;
            if (!timed && Loops.Contains(type))
                loops = loops.Push(activity);
            foreach (var child in activity.Children ?? [])
                if (child is not null)
                    pending.Push((child, loops, timed));
        }

        bool IsLimited(IActivityModel loop) => limited.TryGetValue(loop, out bool known) ? known : limited[loop] = HasLimit(scan, active, loop);
    }

    // A maximum, a budget check in the loop, or a condition in the loop that reads a number or a time and so can count.
    // A loop inside asks its own condition again for each round of the outer loop, so that condition limits only the inner one.
    private static bool HasLimit(WorkflowScan scan, HashSet<IActivityModel> active, IActivityModel loop)
    {
        if (WorkflowScan.Member(loop, "MaxIterations")?.Model.DefinedExpression is { } maximum
            && maximum.Trim() is not ("" or "0" or "-1" or "Nothing" or "null"))
            return true;
        var pending = new Stack<IActivityModel>([loop]);
        while (pending.TryPop(out var activity))
        {
            string type = AnalyzerModels.TypeName(activity);
            if (type == Budget || (activity == loop || !Loops.Contains(type))
                && WorkflowScan.Members(activity).Any(member => scan.IsTest(activity, member) && Counts(scan.Read(activity, member.Model))))
                return true;
            foreach (var child in activity.Children ?? [])
                if (child is not null && active.Contains(child))
                    pending.Push(child);
        }
        return false;
    }

    private static bool Counts(Expression condition) => Enumerable.Range(0, condition.Tokens.Count).Any(index => condition.At(index).IsNumber
        || condition.IsWord(index, "Count", "Length", "Now", "UtcNow", "Today", "Elapsed", "MoveNext", "HasRows")
        || condition.At(index) is { Kind: TokenKind.Word, Member: false } name && condition.TypeOf(name.Value) is { } type
            && type != "System.Boolean" && type.StartsWith("System.", StringComparison.Ordinal) && Vocabulary.Numbers.Contains(type["System.".Length..], csharp: true));
}

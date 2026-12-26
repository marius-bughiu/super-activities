using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// The order in which the steps of a workflow run, as far as the model shows it. A step counts as earlier only if one Sequence runs both.
internal sealed class StepOrder
{
    private const string Sequence = "System.Activities.Statements.Sequence", If = "System.Activities.Statements.If";
    private static readonly string[] Hidden = ["System.Activities.Statements.Flowchart", "System.Activities.Statements.StateMachine"];
    // These run one of their branches.
    private static readonly string[] Choices =
    [
        If, "System.Activities.Statements.Switch`1", "UiPath.Core.Activities.IfElseIf", "UiPath.Core.Activities.IfElseIfV2",
    ];

    private readonly Dictionary<IActivityModel, (IActivityModel? Parent, int Position, int Depth)> _places = new(ReferenceEqualityComparer.Instance);

    internal StepOrder(IActivityModel? root)
    {
        var pending = new Stack<IActivityModel>();
        if (root is not null && _places.TryAdd(root, (null, 0, 0)))
            pending.Push(root);
        while (pending.TryPop(out var parent))
        {
            int position = 0, depth = _places[parent].Depth + 1;
            foreach (var child in parent.Children ?? [])
                if (child is not null && _places.TryAdd(child, (parent, position++, depth)))
                    pending.Push(child);
        }
    }

    // The steps that can store the value which the use reads. A step does not count if a later one always stores a new value before the use.
    internal IEnumerable<T> Reaching<T>(IEnumerable<T> writes, Func<T, IActivityModel> step, IActivityModel use)
    {
        var possible = writes.Where(write => step(write) != use && !Precedes(use, step(write)) && !InOtherBranch(step(write), use)).ToArray();
        var stores = Stores(possible.Select(step));
        IActivityModel? last = null;
        foreach (var store in stores)
            if (AlwaysPrecedes(store, use) && (last is null || Precedes(last, store)))
                last = store;
        if (last is not null)
            possible = possible.Where(write => step(write) == last || Precedes(last, step(write))).ToArray();
        return possible.Where(write => !stores.Any(other => other != step(write) && IsAlwaysAfter(other, step(write)) && Precedes(other, use)));
    }

    // The steps that store a value, and each If that always runs one of them because both of its branches do.
    private HashSet<IActivityModel> Stores(IEnumerable<IActivityModel> steps)
    {
        var stores = new HashSet<IActivityModel>(ReferenceEqualityComparer.Instance);
        var branches = new Dictionary<IActivityModel, int>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<IActivityModel>(steps);
        while (pending.TryDequeue(out var store))
        {
            if (!stores.Add(store))
                continue;
            var (parent, position, _) = _places.GetValueOrDefault(store);
            while (parent is not null && AnalyzerModels.TypeName(parent) == Sequence)
                (parent, position, _) = _places[parent];
            // Without an Else, all of them have the same position.
            if (parent is not null && AnalyzerModels.TypeName(parent) == If && !branches.TryAdd(parent, position) && branches[parent] != position)
                pending.Enqueue(parent);
        }
        return stores;
    }

    // The first step ends before the second one starts, or it contains it. The model does not show the conditions of a flowchart
    // or a state machine. One of them can check the value, so nothing is followed into them or out of them.
    internal bool Precedes(IActivityModel first, IActivityModel second)
    {
        if (first == second || Meet(first, second) is not { } meeting)
            return false;
        return (meeting.Common == first || AnalyzerModels.TypeName(meeting.Common) == Sequence && meeting.First < meeting.Second)
            && !Between(meeting.Common, first).Concat(Between(meeting.Common, second)).Any(step => Hidden.Contains(AnalyzerModels.TypeName(step)));
    }

    // A value of the other branch could only arrive in a later round of a loop.
    private bool InOtherBranch(IActivityModel step, IActivityModel use) =>
        Meet(step, use) is { First: >= 0, Second: >= 0 } meeting && Choices.Contains(AnalyzerModels.TypeName(meeting.Common));

    private IEnumerable<IActivityModel> Between(IActivityModel outer, IActivityModel step)
    {
        while (step != outer && _places[step].Parent is { } parent && (step = parent) != outer)
            yield return step;
    }

    // Whenever the earlier step ran, the later one runs too. Only sequences stand between it and the one that they share.
    private bool IsAlwaysAfter(IActivityModel later, IActivityModel earlier) => Precedes(earlier, later)
        && Between(Meet(earlier, later)!.Value.Common, later).All(step => AnalyzerModels.TypeName(step) == Sequence);

    // The closest activity that contains both, and the positions of its children that lead to them. A position is -1 for the activity itself.
    private (IActivityModel Common, int First, int Second)? Meet(IActivityModel first, IActivityModel second)
    {
        if (!_places.TryGetValue(first, out var left) || !_places.TryGetValue(second, out var right))
            return null;
        int from = -1, to = -1;
        while (first != second)
            if (left.Depth >= right.Depth)
            {
                if (left.Parent is null)
                    return null;
                (first, from) = (left.Parent, left.Position);
                left = _places[first];
            }
            else
            {
                (second, to) = (right.Parent!, right.Position);
                right = _places[second];
            }
        return (first, from, to);
    }

    // Whenever the use runs, the step ran before. Only sequences stand between it and the one that they share.
    private bool AlwaysPrecedes(IActivityModel step, IActivityModel use) => Precedes(step, use)
        && Meet(step, use)!.Value.Common is var common && common != step && Between(common, step).All(outer => AnalyzerModels.TypeName(outer) == Sequence);
}

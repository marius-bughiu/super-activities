using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>
/// Finds the same activity in two versions of a workflow. The IdRef decides first. Type, display name and
/// position follow for activities without a usable IdRef. Each step puts the open activities into a dictionary
/// once, so matching takes O(n) and the order check O(n log n) for n activities.
/// </summary>
internal sealed class NodeMatch
{
    private readonly WorkflowTree _before, _after;
    private readonly Dictionary<WorkflowNode, WorkflowNode> _new = [], _old = [];
    private readonly Dictionary<WorkflowNode, int> _content = [];
    private readonly HashSet<WorkflowNode> _reordered = [];
    private ObjectIndex? _oldObjects, _newObjects;

    internal NodeMatch(WorkflowTree before, WorkflowTree after)
    {
        (_before, _after) = (before, after);
        // Children come first here. A step of a flowchart is nothing but its activity.
        foreach (var node in before.Nodes.Concat(after.Nodes).Reverse())
        {
            var action = node.Type == "FlowStep" ? node.Children.FirstOrDefault() : null;
            _content[node] = HashCode.Combine(ValueDiff.Hash(node.Properties), node.Source.Key?.Index, string.Join('\n', node.Variables.Select(variable => variable.Name)),
                action?.Type, action?.DisplayName, action == null ? 0 : _content[action]);
        }

        // A copy can keep the IdRef of its original. The one in the same place is the original, so the place
        // comes before the content. The document order separates equal copies.
        ById(node => (node.IdRef, node.Type, node.DisplayName, node.Parent?.IdRef, _content[node]));
        ById(node => (node.IdRef, node.Type, node.DisplayName, node.Parent?.IdRef));
        ById(node => (node.IdRef, node.Type, node.DisplayName, _content[node]));
        ById(node => (node.IdRef, node.Type, node.DisplayName));
        // A tool can number all activities again. A unique name with the same content then says more than the ID.
        Unique();
        ById(node => (node.IdRef, node.Type, node.Parent?.IdRef));
        ById(node => (node.IdRef, node.Type));
        // A branch of an Else If has neither an ID nor a name. Its condition says more than the activities inside.
        foreach (var node in before.Nodes)
            if (_new.TryGetValue(node, out var match)) ByValues(node.Children, match.Children);
        // A container without a match belongs to the container of its first matched child.
        foreach (var node in before.Nodes.AsEnumerable().Reverse())
            if (!_new.ContainsKey(node) && node.Children.FirstOrDefault(_new.ContainsKey) is { } child && _new[child].Parent is { } parent
                && !_old.ContainsKey(parent) && parent.Type == node.Type) Add(node, parent);
        if (before.Root is { } old && after.Root is { } root && !_new.ContainsKey(old) && !_old.ContainsKey(root) && old.Type == root.Type) Add(old, root);
        ByPosition();
        Unique();
        ByPosition();
        foreach (var node in before.Nodes) Order(node);
    }

    internal WorkflowNode? After(WorkflowNode before) => _new.GetValueOrDefault(before);
    internal WorkflowNode? Before(WorkflowNode after) => _old.GetValueOrDefault(after);

    internal bool Same(XamlReference before, XamlReference after)
    {
        if (before.Target is not { } first || after.Target is not { } second) return before.Target == after.Target && before.Name == after.Name;
        return Same(first, second) ?? ObjectIndex.Same(_oldObjects ??= Index(_before), first, _newObjects ??= Index(_after), second, Same);

        static ObjectIndex Index(WorkflowTree tree) => new(tree.Source.Members, value => tree.Find(value) != null);
    }

    // Null if neither of them is an activity or a step.
    private bool? Same(XamlObject before, XamlObject after)
    {
        var (old, now) = (_before.Find(before), _after.Find(after));
        return old == null && now == null ? null : old != null && now != null && After(old) == now;
    }

    /// <summary>Whether a matched activity has another parent, another branch or another place in its list.</summary>
    internal bool IsMoved(WorkflowNode before, WorkflowNode after) => before.Slot != after.Slot || _reordered.Contains(before)
        || (before.Parent == null ? after.Parent != null : after.Parent == null || After(before.Parent) != after.Parent);

    private void Add(WorkflowNode before, WorkflowNode after)
    {
        _new.Add(before, after);
        _old.Add(after, before);
    }

    private void ById<TKey>(Func<WorkflowNode, TKey> key) where TKey : notnull =>
        Pair(_before.Nodes.Where(node => node.IdRef != null), _after.Nodes.Where(node => node.IdRef != null), key);

    private void Pair<TKey>(IEnumerable<WorkflowNode> before, IEnumerable<WorkflowNode> after, Func<WorkflowNode, TKey> key, bool sameIds = false) where TKey : notnull
    {
        var open = new Dictionary<TKey, Queue<WorkflowNode>>();
        foreach (var node in before)
        {
            if (_new.ContainsKey(node)) continue;
            if (!open.TryGetValue(key(node), out var queue)) open[key(node)] = queue = new();
            queue.Enqueue(node);
        }
        if (open.Count == 0) return;
        foreach (var node in after)
        {
            if (_old.ContainsKey(node) || !open.TryGetValue(key(node), out var queue) || !queue.TryPeek(out var old)) continue;
            // Two different IDs mean two activities, unless a name says otherwise.
            if (sameIds && old.IdRef != null && node.IdRef != null) continue;
            Add(queue.Dequeue(), node);
        }
    }

    private void Unique()
    {
        var after = Group(_after.Nodes, _old);
        foreach (var (key, node) in Group(_before.Nodes, _new))
            if (node != null && after.GetValueOrDefault(key) is { } match) Add(node, match);

        Dictionary<(string, string, int), WorkflowNode?> Group(List<WorkflowNode> nodes, Dictionary<WorkflowNode, WorkflowNode> matched)
        {
            var found = new Dictionary<(string, string, int), WorkflowNode?>();
            foreach (var node in nodes)
                if (!matched.ContainsKey(node) && node.DisplayName is { } name && !found.TryAdd((node.Type, name, _content[node]), node))
                    found[(node.Type, name, _content[node])] = null;
            return found;
        }
    }

    private void ByValues(List<WorkflowNode> before, List<WorkflowNode> after)
    {
        var open = Group(after, _old);
        if (open.Count == 0) return;
        foreach (var (key, node) in Group(before, _new))
            if (node != null && open.GetValueOrDefault(key) is { } match) Add(node, match);

        Dictionary<(string, string, int), WorkflowNode?> Group(List<WorkflowNode> nodes, Dictionary<WorkflowNode, WorkflowNode> matched)
        {
            var found = new Dictionary<(string, string, int), WorkflowNode?>();
            foreach (var node in nodes)
                if (!matched.ContainsKey(node) && node is { IdRef: null, DisplayName: null, Properties.Count: > 0 } && !found.TryAdd((node.Slot, node.Type, _content[node]), node))
                    found[(node.Slot, node.Type, _content[node])] = null;
            return found;
        }
    }

    // Parents come first in the list, so a match here also opens the children of the matched activity.
    private void ByPosition()
    {
        foreach (var node in _before.Nodes)
        {
            if (!_new.TryGetValue(node, out var match) || node.Children.All(_new.ContainsKey) || match.Children.All(_old.ContainsKey)) continue;
            Pair(node.Children, match.Children, child => (child.Slot, child.Type, child.DisplayName, _content[child]));
            Pair(node.Children.Where(child => child.DisplayName != null), match.Children, child => (child.Slot, child.Type, child.DisplayName));
            Pair(node.Children, match.Children, child => (child.Slot, child.Type), sameIds: true);
        }
    }

    // The longest run of children that kept their order stays. Only the others moved. The entries of a dictionary, such as
    // the cases of a Switch, have a key and no order.
    private void Order(WorkflowNode before)
    {
        if (before.IsGraph || After(before) is not { } after || before.Children.Count < 2) return;
        var positions = new Dictionary<WorkflowNode, int>();
        foreach (var child in after.Children) positions[child] = positions.Count;
        foreach (var slot in before.Children.GroupBy(child => child.Slot))
        {
            var kept = slot.Where(child => child.Source.Key == null && After(child) is { } match && match.Parent == after && match.Slot == child.Slot).ToArray();
            // Patience sorting: tails[n] ends the lowest run of length n + 1.
            var tails = new List<int>();
            var previous = new int[kept.Length];
            for (int i = 0; i < kept.Length; i++)
            {
                int position = positions[After(kept[i])!], low = 0, high = tails.Count;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (positions[After(kept[tails[middle]])!] < position) low = middle + 1;
                    else high = middle;
                }
                previous[i] = low == 0 ? -1 : tails[low - 1];
                if (low == tails.Count) tails.Add(i);
                else tails[low] = i;
            }
            var stays = new HashSet<int>();
            for (int i = tails.Count == 0 ? -1 : tails[^1]; i >= 0; i = previous[i]) stays.Add(i);
            for (int i = 0; i < kept.Length; i++)
                if (!stays.Contains(i)) _reordered.Add(kept[i]);
        }
    }
}

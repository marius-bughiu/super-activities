using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>
/// Finds the same activity in two versions of a workflow. The IdRef decides first, unless a tool numbered the
/// activities again. Type, display name and position follow for activities without a usable IdRef. Each step puts the
/// open activities into a dictionary once, so matching takes O(n) and the order check O(n log n) for n activities.
/// </summary>
internal sealed class NodeMatch
{
    private readonly WorkflowTree _before, _after;
    private readonly Dictionary<WorkflowNode, WorkflowNode> _new = [], _old = [];
    private readonly Dictionary<WorkflowNode, int> _content = [];
    private readonly HashSet<WorkflowNode> _reordered = [];
    private readonly HashSet<string> _renumbered = new(StringComparer.Ordinal);
    private readonly ObjectMatch _objects;

    internal NodeMatch(WorkflowTree before, WorkflowTree after)
    {
        (_before, _after) = (before, after);
        ObjectIndex first = new(before.Source.Members, value => before.Find(value) != null), second = new(after.Source.Members, value => after.Find(value) != null);
        _objects = new(first, second, Same);
        var whole = new Dictionary<WorkflowNode, int>();
        Hash(before.Nodes, node => Content(node, first.Shared), whole);
        Hash(after.Nodes, node => Content(node, second.Shared), whole);
        FindNewNumbers(whole);

        // A copy can keep the IdRef of its original. The one in the same place is the original, so the place
        // comes before the content. The document order separates equal copies.
        ById(node => (Id(node), node.Type, node.DisplayName, Id(node.Parent), _content[node]));
        ById(node => (Id(node), node.Type, node.DisplayName, Id(node.Parent)));
        ById(node => (Id(node), node.Type, node.DisplayName, _content[node]));
        ById(node => (Id(node), node.Type, node.DisplayName));
        // A unique name with the same content says more than an ID with another name.
        Unique();
        ById(node => (Id(node), node.Type, Id(node.Parent)));
        ById(node => (Id(node), node.Type));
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

        int Content(WorkflowNode node, IReadOnlyDictionary<XamlObject, int> shared)
        {
            // A step of a flowchart is nothing but its activity.
            var action = node.IsFlowStep ? node.Children.FirstOrDefault() : null;
            return _content[node] = HashCode.Combine(ValueDiff.Hash(node.Properties, shared), node.Source.Key?.Index, string.Join('\n', node.Variables.Select(variable => variable.Name).Order(StringComparer.Ordinal)),
                action?.Type, action?.DisplayName, action == null ? 0 : _content[action]);
        }
    }

    /// <summary>
    /// Equal for two workflows with the same activities, also if a tool wrote branches, cases or steps in another order. Null for
    /// a single activity, which says too little.
    /// </summary>
    internal static (int, int)? Fingerprint(WorkflowTree tree)
    {
        if (tree.Nodes.Count < 2) return null;
        var shared = new ObjectIndex(tree.Source.Members, value => tree.Find(value) != null).Shared;
        var whole = new Dictionary<WorkflowNode, int>();
        Hash(tree.Nodes, node => HashCode.Combine(ValueDiff.Hash(node.Properties, shared), node.Source.Key?.Index), whole);
        return (tree.Nodes.Count, whole[tree.Nodes[0]]);
    }

    // whole: Receives a hash of each activity with everything inside it. Children come first.
    private static void Hash(List<WorkflowNode> nodes, Func<WorkflowNode, int> content, Dictionary<WorkflowNode, int> whole)
    {
        foreach (var node in nodes.AsEnumerable().Reverse())
        {
            var hash = new HashCode();
            hash.Add((node.Type, node.DisplayName, node.Slot, content(node)));
            // Only the activities of one list have an order. The branches of an If have none, and neither have steps and cases.
            int all = 0;
            foreach (var slot in node.Children.GroupBy(child => child.Slot))
            {
                var list = new HashCode();
                foreach (var child in slot)
                    if (node.IsGraph || child.IsEntry) unchecked { all += whole[child]; }
                    else list.Add(whole[child]);
                unchecked { all += list.ToHashCode(); }
            }
            hash.Add(all);
            whole[node] = hash.ToHashCode();
        }
    }

    internal WorkflowNode? After(WorkflowNode before) => _new.GetValueOrDefault(before);
    internal WorkflowNode? Before(WorkflowNode after) => _old.GetValueOrDefault(after);

    internal bool Same(XamlReference before, XamlReference after) => _objects.Same(before, after);
    internal bool Resembles(XamlObject before, XamlObject after) => _objects.Resembles(before, after);

    // Null if neither of them is an activity or a step.
    private bool? Same(XamlObject before, XamlObject after)
    {
        var (old, now) = (_before.Find(before), _after.Find(after));
        return old == null && now == null ? null : old != null && now != null && After(old) == now;
    }

    /// <summary>Whether a matched activity has another parent, another branch or another place in its list.</summary>
    internal bool IsMoved(WorkflowNode before, WorkflowNode after) => before.Slot != after.Slot || _reordered.Contains(before)
        || (before.Parent == null ? after.Parent != null : after.Parent == null || After(before.Parent) != after.Parent);

    // Two types of numbers do not depend on each other, such as Sequence_1 and LogMessage_1.
    private string? Id(WorkflowNode? node) => node == null || _renumbered.Contains(node.Type) ? null : node.IdRef;

    /// <summary>
    /// Finds the types whose activities have new IDs: The same activity stands in the same place, but with the ID of
    /// another one. Its ID then says nothing. A new ID says nothing about the others, because it can belong to a copy.
    /// </summary>
    // whole: The hash of an activity with everything inside it.
    private void FindNewNumbers(Dictionary<WorkflowNode, int> whole)
    {
        if (_before.Root is not { } old || _after.Root is not { } root) return;
        var owners = _before.Nodes.Where(node => node.IdRef != null).ToLookup(node => node.IdRef!, StringComparer.Ordinal);
        // Another connection can lead to the right one, so an activity counts twice: next to an equal one and next to another one.
        var seen = new HashSet<(WorkflowNode, bool)>();
        var places = new Dictionary<WorkflowNode, Dictionary<(string Name, string? Key, int Connection), WorkflowNode[]>>();
        var open = new Stack<(WorkflowNode Before, WorkflowNode After)>([(old, root)]);
        while (open.TryPop(out var pair))
        {
            var (before, after) = pair;
            bool same = Same(before, after);
            if (!seen.Add((before, same))) continue;
            // The neighbor of a deleted activity can be equal to it. It is no sign of new numbers then.
            if (same && before.IdRef != null && after.IdRef != null && before.IdRef != after.IdRef
                && owners[after.IdRef].Any(owner => !Same(owner, before) || before.Parent is { } box && after.Parent is { } other && Same(box, other))) _renumbered.Add(after.Type);
            var others = Places(_after, after);
            foreach (var (place, inner) in Places(_before, before))
                if (!others.TryGetValue(place, out var match)) continue;
                else if (place.Connection < 0) Children(inner, match);
                else open.Push((inner[0], match[0]));
        }

        bool Same(WorkflowNode one, WorkflowNode other) => whole[one] == whole[other];

        // The place of a step is the connection that leads to it, and the place of a case is its value. The others have a list for each branch.
        Dictionary<(string Name, string? Key, int Connection), WorkflowNode[]> Places(WorkflowTree tree, WorkflowNode node)
        {
            if (places.TryGetValue(node, out var known)) return known;
            var found = places[node] = [];
            foreach (var member in node.Properties)
                for (int i = 0; i < member.Items.Count; i++)
                    if (member.Items[i] is XamlReference { Target: { } target } link && tree.Find(target) is { } step) found[(member.Key, link.Key?.Index, link.Key == null ? i : 0)] = [step];
            if (!node.IsGraph)
                foreach (var list in node.Children.GroupBy(child => (child.Slot, child.Source.Key?.Index))) found[(list.Key.Slot, list.Key.Index, -1)] = [.. list];
            return found;
        }

        void Children(WorkflowNode[] first, WorkflowNode[] second)
        {
            int start = 0, end = 0, shorter = Math.Min(first.Length, second.Length);
            while (start < shorter && Same(first[start], second[start])) start++;
            while (end < shorter - start && Same(first[^(end + 1)], second[^(end + 1)])) end++;
            for (int i = 0; i < start; i++) open.Push((first[i], second[i]));
            for (int i = 1; i <= end; i++) open.Push((first[^i], second[^i]));
            if (first.Length != second.Length) return;
            // Something changed inside these.
            for (int i = start; i < first.Length - end; i++)
                if ((first[i].Type, first[i].DisplayName) == (second[i].Type, second[i].DisplayName)) open.Push((first[i], second[i]));
        }
    }

    private void Add(WorkflowNode before, WorkflowNode after)
    {
        _new.Add(before, after);
        _old.Add(after, before);
    }

    private void ById<TKey>(Func<WorkflowNode, TKey> key) where TKey : notnull =>
        Pair(_before.Nodes.Where(node => Id(node) != null), _after.Nodes.Where(node => Id(node) != null), key);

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
            if (sameIds && Id(old) != null && Id(node) != null) continue;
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
            Pair(node.Children.Where(child => child.Source.Key != null), match.Children, child => (child.Slot, child.Type, child.Source.Key?.Index), sameIds: true);
            Pair(node.Children, match.Children, child => (child.Slot, child.Type), sameIds: true);
        }
    }

    // The longest run of children that kept their order stays. Only the others moved. A key alone does not make an activity
    // the entry of a dictionary, because a list ignores it and runs its activities in their order.
    private void Order(WorkflowNode before)
    {
        if (before.IsGraph || After(before) is not { } after || before.Children.Count < 2) return;
        var positions = new Dictionary<WorkflowNode, int>();
        foreach (var child in after.Children) positions[child] = positions.Count;
        foreach (var slot in before.Children.GroupBy(child => child.Slot))
        {
            var kept = slot.Where(child => !child.IsEntry && After(child) is { } match && match.Parent == after && match.Slot == child.Slot).ToArray();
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

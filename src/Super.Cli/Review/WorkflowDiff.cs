using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>Compares two versions of one workflow.</summary>
internal static class WorkflowDiff
{
    private static readonly WorkflowTree Empty = new(new(XamlTypeName.Of(XamlTypeName.Activities, "Activity")));

    // before: Null for a new file. All its activities are then additions.
    internal static List<ItemChange> Compare(WorkflowTree? before, WorkflowTree after)
    {
        before ??= Empty;
        var changes = new List<ItemChange>();
        var match = new NodeMatch(before, after);
        var values = new ValueDiff(match.Same, match.Resembles);

        var workflow = values.Compare(before.Properties, after.Properties);
        if (before.Class != after.Class && before != Empty) workflow.Insert(0, new("Class", ValueDiff.Text(before.Class), ValueDiff.Text(after.Class)));
        if (before.Annotation != after.Annotation) workflow.Add(new("Annotation", ValueDiff.Text(before.Annotation), ValueDiff.Text(after.Annotation)));
        if (workflow.Count > 0) changes.Add(new(ChangeKind.Changed, ItemKind.Workflow, after.Class) { Properties = workflow });

        Named(before.Arguments, after.Arguments, argument => argument.Name, argument => (argument.Direction, argument.TypeKey), argument => argument.Properties,
            (kind, old, now) =>
            {
                var current = (now ?? old)!;
                var properties = values.Compare(old?.Properties ?? [], now?.Properties ?? []).Select(property => property with { Subject = current.Name }).ToList();
                if (old?.Annotation != now?.Annotation) properties.Add(new("Annotation", ValueDiff.Text(old?.Annotation), ValueDiff.Text(now?.Annotation)));
                if (old != null && now != null && old.TypeKey != now.TypeKey) properties.Insert(0, new("Type", Type(old), Type(now)));
                return kind == ChangeKind.Changed && properties.Count == 0 ? null : new(kind, ItemKind.Argument, current.Name)
                {
                    OldName = kind == ChangeKind.Renamed ? old!.Name : null, Type = $"{current.Direction} {current.Type}".Trim(), Line = now?.Line, OldLine = old?.Line, Properties = properties
                };

                static XamlText Type(WorkflowArgument argument) => new(TextKind.Type, $"{argument.Direction} {argument.Type}".Trim(), canonical: argument.TypeKey);
            });
        Set(before.Imports, after.Imports, ItemKind.Import);
        Set(before.References, after.References, ItemKind.Reference);

        foreach (var node in after.Nodes)
        {
            var old = match.Before(node);
            var properties = values.Compare(Own(old), Own(node));
            if (old == null) properties.RemoveAll(property => property.After is XamlText { Kind: TextKind.Null });
            else
            {
                if (old.DisplayName != node.DisplayName) properties.Insert(0, new("DisplayName", ValueDiff.Text(old.DisplayName), ValueDiff.Text(node.DisplayName)));
                if (old.Source.Type.Key != node.Source.Type.Key)
                    properties.Insert(0, new("Type", new XamlText(TextKind.Type, old.Type, canonical: old.Source.Type.Key), new XamlText(TextKind.Type, node.Type, canonical: node.Source.Type.Key)));
            }
            // The value of a case in a Switch.
            properties.InsertRange(0, values.Compare("Key", old?.Source.Key, node.Source.Key));
            if (old?.Source.Annotation != node.Source.Annotation) properties.Add(new("Annotation", ValueDiff.Text(old?.Source.Annotation), ValueDiff.Text(node.Source.Annotation)));
            bool moved = old != null && match.IsMoved(old, node);
            if (old == null || moved || properties.Count > 0)
                changes.Add(Activity(old == null ? ChangeKind.Added : moved ? ChangeKind.Moved : ChangeKind.Changed, old, node, properties));
            Variables(old, node);
        }
        foreach (var node in before.Nodes)
        {
            if (match.After(node) != null) continue;
            changes.Add(Activity(ChangeKind.Removed, node, null, values.Compare(Own(node), []).Where(property => property.Before is not XamlText { Kind: TextKind.Null }).ToArray()));
            Variables(node, null);
        }
        return changes;

        static IReadOnlyList<XamlMember> Own(WorkflowNode? node) => node?.Properties ?? [];

        void Variables(WorkflowNode? old, WorkflowNode? now) =>
            Named(old?.Variables ?? [], now?.Variables ?? [], variable => variable.Name, variable => variable.TypeKey, variable => variable.Properties, (kind, first, second) =>
            {
                var current = (second ?? first)!;
                // The default value of a variable is assigned to the variable.
                var properties = values.Compare(first?.Properties ?? [], second?.Properties ?? []).Select(property => property with { Subject = current.Name }).ToList();
                if (first?.Annotation != second?.Annotation) properties.Add(new("Annotation", ValueDiff.Text(first?.Annotation), ValueDiff.Text(second?.Annotation)));
                if (first != null && second != null && first.TypeKey != second.TypeKey)
                    properties.Insert(0, new("Type", new XamlText(TextKind.Type, first.Type, canonical: first.TypeKey), new XamlText(TextKind.Type, second.Type, canonical: second.TypeKey)));
                return kind == ChangeKind.Changed && properties.Count == 0 ? null : new(kind, ItemKind.Variable, current.Name)
                {
                    OldName = kind == ChangeKind.Renamed ? first!.Name : null, Type = current.Type, Line = second?.Line, OldLine = first?.Line,
                    Container = Path((now ?? old)!, inside: true), IdRef = (now ?? old)!.IdRef, Properties = properties
                };
            });

        void Set(SortedSet<string> old, SortedSet<string> now, ItemKind item)
        {
            changes.AddRange(now.Except(old, StringComparer.Ordinal).Select(name => new ItemChange(ChangeKind.Added, item, name)));
            changes.AddRange(old.Except(now, StringComparer.Ordinal).Select(name => new ItemChange(ChangeKind.Removed, item, name)));
        }

        // Arguments and variables have no ID. A new name with the same signature in place of a missing one is
        // a new name for the same item. Their order in the file has no effect.
        void Named<T, TSignature>(IReadOnlyList<T> old, IReadOnlyList<T> now, Func<T, string> name, Func<T, TSignature> signature,
            Func<T, IReadOnlyList<XamlMember>> properties, Func<ChangeKind, T?, T?, ItemChange?> create) where T : class where TSignature : notnull
        {
            var open = new Dictionary<string, Queue<T>>(StringComparer.Ordinal);
            foreach (var item in old)
            {
                if (!open.TryGetValue(name(item), out var queue)) open[name(item)] = queue = new();
                queue.Enqueue(item);
            }
            var pairs = now.Select(item => (Now: item, Old: open.TryGetValue(name(item), out var queue) && queue.TryDequeue(out var same) ? same : null)).ToArray();
            var gone = open.Values.SelectMany(queue => queue).ToHashSet<object>(ReferenceEqualityComparer.Instance);
            var fresh = pairs.Where(pair => pair.Old == null).Select(pair => pair.Now).ToHashSet<object>(ReferenceEqualityComparer.Instance);
            // The one missing item with a signature belongs to the one new item. If there are several, a new item
            // must stand behind the same neighbor as the missing one. Anything else would be a guess.
            var renamed = new Dictionary<object, T>(ReferenceEqualityComparer.Instance);
            var candidates = Places(now, fresh).ToLookup(place => signature(place.Item));
            foreach (var group in Places(old, gone).GroupBy(place => signature(place.Item)))
            {
                var (missing, others) = (group.ToArray(), candidates[group.Key].ToArray());
                var places = missing.Where(place => place.Neighbor != null).ToLookup(place => place.Neighbor);
                foreach (var (item, neighbor) in others)
                {
                    var source = missing.Length == 1 && others.Length == 1 ? missing[0].Item : neighbor == null ? null : places[neighbor].FirstOrDefault().Item;
                    if (source != null && values.Same(properties(source), properties(item)) && gone.Remove(source)) renamed[item] = source;
                }
            }
            foreach (var (item, same) in pairs)
            {
                var source = same ?? renamed.GetValueOrDefault(item);
                if (create(source == null ? ChangeKind.Added : same == null ? ChangeKind.Renamed : ChangeKind.Changed, source, item) is { } change) changes.Add(change);
            }
            foreach (var item in old)
                if (gone.Contains(item) && create(ChangeKind.Removed, item, null) is { } change) changes.Add(change);

            // The name of the kept item in front of each selected one, empty at the start, or null behind another selected one.
            List<(T Item, string? Neighbor)> Places(IReadOnlyList<T> items, HashSet<object> selected)
            {
                var places = new List<(T, string?)>();
                string? neighbor = "";
                foreach (var item in items)
                {
                    if (selected.Contains(item)) places.Add((item, neighbor));
                    neighbor = selected.Contains(item) ? null : name(item);
                }
                return places;
            }
        }
    }

    private static ItemChange Activity(ChangeKind kind, WorkflowNode? old, WorkflowNode? now, IReadOnlyList<PropertyChange> properties) => new(kind, ItemKind.Activity, (now ?? old)!.Label)
    {
        Type = (now ?? old)!.Type, IdRef = (now ?? old)!.IdRef, OldIdRef = old != null && now != null && old.IdRef != now.IdRef ? old.IdRef : null,
        Line = now?.Line, OldLine = old?.Line, Container = Path((now ?? old)!), OldContainer = kind == ChangeKind.Moved ? Path(old!) : [], Properties = properties
    };

    /// <summary>The nearest activities around a node. A file can nest hundreds, which would hide the rest of a report.</summary>
    private static List<string> Path(WorkflowNode node, bool inside = false)
    {
        const int nearest = 4;
        var path = new List<string>();
        if (inside) path.Add(node.Label);
        string slot = node.Slot;
        for (var parent = node.Parent; parent != null; (slot, parent) = (parent.Slot, parent.Parent))
        {
            if (parent.Type == "FlowStep") continue; // It only carries the activity, whose name it would repeat.
            if (path.Count == nearest)
            {
                path.Add("...");
                break;
            }
            path.Add(slot.Length == 0 ? parent.Label : $"{parent.Label} ({slot})");
        }
        path.Reverse();
        return path;
    }
}

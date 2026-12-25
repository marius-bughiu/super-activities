using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>One value that differs. A null side does not exist in that version.</summary>
internal sealed record PropertyChange(string Name, XamlValue? Before, XamlValue? After)
{
    /// <summary>
    /// Names of what the value is assigned to, if the property name does not say it. They can mean a credential. The names of
    /// both versions count, because one edit can change the target and the value.
    /// </summary>
    internal IReadOnlyCollection<string> Targets { get; init; } = [];
    /// <summary>The kind of credential that the value is together with the others, although it can be too short alone.</summary>
    internal string? PartOf { get; init; }
    /// <summary>The languages of both versions if the value is the source in Invoke Code. The file has it as a plain text.</summary>
    internal IReadOnlyCollection<TextKind> Languages { get; init; } = [];
}

/// <summary>
/// Compares properties. Each member and item is visited once, except that aligning a list compares equal items
/// at both ends first, so the time grows with the size of the values and their nesting.
/// </summary>
// same: Whether two references lead to the same step or object in both files.
// resembles: Whether two objects are the same one, although a type, an annotation or an object behind a reference can differ.
// flow: The credentials of values that another place uses.
internal sealed class ValueDiff(Func<XamlReference, XamlReference, bool> same, Func<XamlObject, XamlObject, bool>? resembles = null, CredentialFlow? flow = null)
{
    private readonly Dictionary<WorkflowNode, string[]> _targets = [];
    private readonly Dictionary<Place, string[]> _places = [];
    private readonly AssignmentTarget _target = new();

    /// <summary>The properties of an activity. Null for an activity that one version does not have.</summary>
    internal List<PropertyChange> Compare(WorkflowNode? before, WorkflowNode? after)
    {
        var result = Compare(before?.Properties ?? [], after?.Properties ?? [], [.. Targets(before).Union(Targets(after))]);
        if (Languages(before).Union(Languages(after)).ToArray() is { Length: > 0 } languages && result.FindIndex(property => property.Name == "Code") is >= 0 and var code)
            result[code] = result[code] with { Languages = languages };
        return result;
    }

    /// <summary>The properties of an argument or a variable. Null for one that a version does not have. Its values are assigned to it.</summary>
    internal List<PropertyChange> Compare(WorkflowItem? before, WorkflowItem? after) =>
        Compare(before?.Properties ?? [], after?.Properties ?? [], [(after ?? before)!.Name, .. Used(before?.Source).Union(Used(after?.Source))]);

    private IReadOnlyCollection<string> Used(XamlObject? value) => flow?.Names(value) ?? [];

    private static TextKind[] Languages(WorkflowNode? node) => node?.Type != "InvokeCode" ? []
        : [node.Properties.Any(member => member.Name == "Language" && member.Items is [XamlText { Text: "CSharp" }]) ? TextKind.CSharp : TextKind.VisualBasic];

    // targets: Names of what all the values are assigned to, such as their variable.
    internal List<PropertyChange> Compare(IReadOnlyList<XamlMember> before, IReadOnlyList<XamlMember> after, params string[] targets)
    {
        var result = List(before, after);
        // The other parts of a credential can be equal in both versions. The result does not have them.
        return result.Exists(change => change.Targets.Count > 0) && (SafeText.Joined(List(before, [])) ?? SafeText.Joined(List([], after))) is { } credential
            ? result.ConvertAll(change => change with { PartOf = change.Targets.Count > 0 ? credential : null }) : result;

        List<PropertyChange> List(IReadOnlyList<XamlMember> first, IReadOnlyList<XamlMember> second)
        {
            var values = new List<PropertyChange>();
            Members("", first, second, values, targets);
            return values;
        }
    }

    internal List<PropertyChange> Compare(string name, XamlValue? before, XamlValue? after)
    {
        var result = new List<PropertyChange>();
        if (before != null || after != null) Values(name, before, after, result, []);
        return result;
    }

    // A value can be a tree of activities, such as a Literal inside a conversion for the argument Password.
    private string[] Targets(WorkflowNode? node)
    {
        if (node == null) return [];
        if (!_targets.TryGetValue(node, out var names))
            _targets[node] = names = Inside([.. Targets(node.Parent).Union(Targets(node.Place))], "", node.Source);
        return names;
    }

    // Password["first"].Value belongs to the password, although neither the key nor the inner property says so.
    private string[] Targets(Place? place)
    {
        if (place == null) return [];
        if (!_places.TryGetValue(place, out var names)) _places[place] = names = With(Targets(place.Outer), place.Name);
        return names;
    }

    private static string[] With(string[] targets, string path) => SafeText.Credential(path) is { } name ? [.. targets.Union([name])] : targets;

    // Everything in an object belongs to the property that holds the object, to the properties that use it in another place, and to the
    // target if the object is an assignment.
    private string[] Inside(string[] targets, string path, XamlObject value)
    {
        string[] own = _target.Credentials(value);
        var used = Used(value);
        return With(own.Length + used.Count == 0 ? targets : [.. targets.Union(own).Union(used)], path);
    }

    private void Members(string path, IReadOnlyList<XamlMember> before, IReadOnlyList<XamlMember> after, List<PropertyChange> result, string[] targets)
    {
        var old = before.ToDictionary(member => member.Key, StringComparer.Ordinal);
        var names = after.Select(member => member.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var member in after) Items(Join(path, member.Name), old.GetValueOrDefault(member.Key)?.Items ?? [], member.Items, member.IsDictionary, result, targets);
        foreach (var member in before)
            if (!names.Contains(member.Key)) Items(Join(path, member.Name), member.Items, [], member.IsDictionary, result, targets);
    }

    // The items of a JSON list have no property name.
    internal static string Join(string path, string name) => path.Length == 0 ? name : name.Length == 0 ? path : $"{path}.{name}";

    private void Items(string path, IReadOnlyList<XamlValue> before, IReadOnlyList<XamlValue> after, bool isDictionary, List<PropertyChange> result, string[] targets)
    {
        if (Keys(before) is { } old && Keys(after) is { } now && old.Count + now.Count > 0)
        {
            targets = With(targets, path); // The path of an entry ends with its key.
            foreach (var (key, item) in now) Values(Named(path, key), old.GetValueOrDefault(key), item, result, targets);
            foreach (var (key, item) in old)
                if (!now.ContainsKey(key)) Values(Named(path, key), item, null, result, targets);
            if (isDictionary) return;
            // Here the keys only say which entries belong together. The property can be a list, which ignores them.
            var kept = before.Where(item => now.ContainsKey(item.Key!.Index)).ToArray();
            var others = after.Where(item => old.ContainsKey(item.Key!.Index)).ToArray();
            if (!kept.Select(item => item.Key!.Index).SequenceEqual(others.Select(item => item.Key!.Index))) result.Add(new(path + " order", Order(kept), Order(others)));
            return;
        }
        // One edit in a list must not report every item behind it.
        int start = 0, end = 0, shorter = Math.Min(before.Count, after.Count);
        while (start < shorter && Same(before[start], after[start])) start++;
        while (end < shorter - start && Same(before[^(end + 1)], after[^(end + 1)])) end++;
        bool list = before.Count > 1 || after.Count > 1;
        if (list) targets = With(targets, path);
        for (int i = start; i < Math.Max(before.Count, after.Count) - end; i++)
            Values(list ? $"{path}[{i}]" : path, i < before.Count - end ? before[i] : null, i < after.Count - end ? after[i] : null, result, targets);
    }

    internal static string Named(string path, string key) => $"{path}[{key}]";

    private static XamlText Order(XamlValue[] items) => new(TextKind.Literal, string.Join(", ", items.Select(item => item.Key!.Text))) { Line = items[0].Line };

    /// <summary>The entries by their keys. Null if one has none or two have the same.</summary>
    private static Dictionary<string, XamlValue>? Keys(IReadOnlyList<XamlValue> items)
    {
        if (items.Count > 0 && items[0].Key == null) return null;
        var keys = new Dictionary<string, XamlValue>(StringComparer.Ordinal);
        foreach (var item in items)
            if (item.Key == null || !keys.TryAdd(item.Key.Index, item)) return null;
        return keys;
    }

    private void Values(string path, XamlValue? before, XamlValue? after, List<PropertyChange> result, string[] targets)
    {
        if (before != null && after != null && (before.Key ?? after.Key) != null) Values(path + " key", before.Key, after.Key, result, []);
        if (IsSameObject(before, after)) return;
        // The definition of an object moved here from another place. Compare the two definitions, or an object that only has another
        // type would look like two objects with the same values.
        if (before is XamlReference { Target: { } source } && after is XamlObject moved && moved.Original == moved && resembles?.Invoke(source, moved) == true)
        {
            int count = result.Count;
            Objects(source, moved);
            if (result.Count > count) return;
        }
        // The new place of a definition shows what changed in it.
        if (before is XamlObject origin && after is XamlReference { Target: { } target } && resembles?.Invoke(origin.Original, target) == true) before = Reference(origin);
        if (before is XamlObject old && after is XamlObject now) Objects(old, now);
        else if (before is XamlObject || after is XamlObject)
        {
            // Only one side is an object. Show its values, and its type if it has none or replaces something else.
            int count = result.Count;
            bool both = before != null && after != null;
            if (both) Whole();
            if (before is XamlObject removed) Members(Place(removed), removed.Members, [], result, Inside(targets, path, removed));
            if (after is XamlObject added) Members(Place(added), [], added.Members, result, Inside(targets, path, added));
            if (result.Count == count) Whole();

            void Whole() => result.Add(new(path, before is XamlObject left ? TypeOf(left) : before, after is XamlObject right ? TypeOf(right) : after) { Targets = targets });
            // The only text of a list is not the list.
            string Place(XamlObject value) => both && value.Members is [{ Name: "", Items.Count: 1 }] ? path + "[0]" : path;
        }
        else if (before is XamlText first && after is XamlText second)
        {
            bool same = first.Kind == second.Kind && first.Canonical == second.Canonical;
            if (!same) result.Add(new(path, first, second) { Targets = targets });
            // The new value does not say that it has another type too, or that its prefix stands for another namespace.
            if (!SameType(first, second)) result.Add(new(path + " type", first.Type is { } from ? TypeText(from) : null, second.Type is { } to ? TypeText(to) : null));
            if (!SameNamespaces(first, second) && (same || first.Namespaces.Count > 0 && second.Namespaces.Count > 0)) result.Add(new(path + " namespace", Other(first, second), Other(second, first)));

            static XamlText? Other(XamlText one, XamlText other) => Text(one.Namespaces.Except(other.Namespaces, StringComparer.Ordinal).FirstOrDefault() ?? one.Namespaces.FirstOrDefault());
        }
        else if (before == null || after == null || !Same(before, after)) result.Add(new(path, before, after) { Targets = targets });

        void Objects(XamlObject first, XamlObject second)
        {
            if (first.Type.Key != second.Type.Key) result.Add(new(path, TypeOf(first), TypeOf(second)));
            if (first.Annotation != second.Annotation) result.Add(new(Join(path, "Annotation"), Text(first.Annotation), Text(second.Annotation)));
            Members(path, first.Members, second.Members, result, Inside(Inside(targets, path, first), path, second));
        }
    }

    internal static XamlText? Text(string? text) => text == null ? null : new(TextKind.Literal, text);
    private static XamlText TypeText(XamlTypeName type) => new(TextKind.Type, type.Text, canonical: type.Key);
    private static XamlText TypeOf(XamlObject value) => TypeText(value.Type);

    // An attribute has no type, because the property has only one. An element for the same property then has this type,
    // so one side without a type is no change.
    private static bool SameType(XamlText before, XamlText after) =>
        before.HasOwnType == after.HasOwnType && (before.Type == null || after.Type == null || before.Type.Key == after.Type.Key);

    // Here too the side with a type says what the property takes. A markup extension has a type also in a string.
    private static bool SameNamespaces(XamlText before, XamlText after) =>
        before.Kind == TextKind.Literal && (before.IsString || after.IsString) || before.Namespaces.SequenceEqual(after.Namespaces);

    // A serializer defines an object where it meets it first, and writes a reference everywhere else. So one version can have
    // the definition where the other one has a reference.
    private bool IsSameObject(XamlValue? before, XamlValue? after) => before is XamlReference != after is XamlReference
        && (before as XamlReference ?? Reference(before)) is { } first && (after as XamlReference ?? Reference(after)) is { } second && same(first, second);

    private static XamlReference? Reference(XamlValue? value) => value is XamlObject target ? new(target.Name ?? "") { Target = target.Original, Label = target.Label, Line = target.Line } : null;

    internal bool Same(XamlValue? before, XamlValue? after) => (before, after) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        _ when !Same(before.Key, after.Key) => false,
        _ when IsSameObject(before, after) => true,
        (XamlText first, XamlText second) => first.Kind == second.Kind && first.Canonical == second.Canonical && SameNamespaces(first, second) && SameType(first, second),
        (XamlReference first, XamlReference second) => same(first, second),
        (XamlObject first, XamlObject second) => first.Type.Key == second.Type.Key && first.Annotation == second.Annotation
            && Same(first.Members, second.Members),
        _ => false
    };

    internal bool Same(IReadOnlyList<XamlMember> before, IReadOnlyList<XamlMember> after)
    {
        if (before.Count != after.Count) return false;
        var old = before.ToDictionary(member => member.Key, StringComparer.Ordinal);
        return after.All(member => old.GetValueOrDefault(member.Key) is { } other && other.Items.Count == member.Items.Count
            && (member.IsDictionary && Keys(other.Items) is { } first && Keys(member.Items) is { } second ? second.All(entry => Same(first.GetValueOrDefault(entry.Key), entry.Value))
                : other.Items.Zip(member.Items).All(pair => Same(pair.First, pair.Second))));
    }

    /// <summary>Equal for equal values. It leaves out the types of texts, which one side may not know.</summary>
    // known: The hashes of objects, for a definition as for a reference. All other references are equal.
    internal static int Hash(IEnumerable<XamlMember> members, IReadOnlyDictionary<XamlObject, int>? known = null)
    {
        int sum = 0;
        foreach (var member in members)
        {
            var hash = new HashCode();
            hash.Add(member.Key);
            if (member.IsDictionary && Keys(member.Items) is { } entries) hash.Add(entries.Values.Aggregate(0, (all, item) => unchecked(all + Hash(item, known))));
            else foreach (var item in member.Items) hash.Add(Hash(item, known));
            unchecked { sum += hash.ToHashCode(); } // The order of the attributes does not matter.
        }
        return sum;
    }

    private static int Hash(XamlValue value, IReadOnlyDictionary<XamlObject, int>? known) => HashCode.Combine(value.Key?.Index, value switch
    {
        XamlText text => HashCode.Combine(text.Kind, text.Canonical),
        XamlObject item => HashCode.Combine(item.Type.Key, known != null && known.TryGetValue(item.Original, out int hash) ? hash : Hash(item.Members, known)),
        XamlReference { Target: { } target } when known != null && known.TryGetValue(target, out int hash) => HashCode.Combine(target.Type.Key, hash),
        _ => 0
    });
}

using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>One value that differs. A null side does not exist in that version.</summary>
// Subject: What the value is assigned to, if the property name does not say it. It can name a credential.
// OldSubject: The same in the first version. One edit can change the target and the value.
internal sealed record PropertyChange(string Name, XamlValue? Before, XamlValue? After, string? Subject = null, string? OldSubject = null);

/// <summary>
/// Compares properties. Each member and item is visited once, except that aligning a list compares equal items
/// at both ends first, so the time grows with the size of the values and their nesting.
/// </summary>
// same: Whether two references lead to the same step or object in both files.
// resembles: Whether two objects are the same one, although a type, an annotation or an object behind a reference can differ.
internal sealed class ValueDiff(Func<XamlReference, XamlReference, bool> same, Func<XamlObject, XamlObject, bool>? resembles = null)
{
    internal List<PropertyChange> Compare(IReadOnlyList<XamlMember> before, IReadOnlyList<XamlMember> after)
    {
        var result = new List<PropertyChange>();
        Members("", before, after, result, default);
        return result;
    }

    internal List<PropertyChange> Compare(string name, XamlValue? before, XamlValue? after)
    {
        var result = new List<PropertyChange>();
        if (before != null || after != null) Values(name, before, after, result, default);
        return result;
    }

    private void Members(string path, IReadOnlyList<XamlMember> before, IReadOnlyList<XamlMember> after, List<PropertyChange> result, (string? Old, string? New) subject)
    {
        var old = before.ToDictionary(member => member.Key, StringComparer.Ordinal);
        var names = after.Select(member => member.Key).ToHashSet(StringComparer.Ordinal);
        // The target of an assignment says what its value is.
        subject = (Target(before) ?? subject.Old, Target(after) ?? subject.New);
        foreach (var member in after) Items(Join(path, member.Name), old.GetValueOrDefault(member.Key)?.Items ?? [], member.Items, result, subject);
        foreach (var member in before)
            if (!names.Contains(member.Key)) Items(Join(path, member.Name), member.Items, [], result, subject);

        static string? Target(IReadOnlyList<XamlMember> members) =>
            members.FirstOrDefault(member => member.Key == "To")?.Items is [XamlText target] ? target.Text : null;
    }

    // The items of a JSON list have no property name.
    private static string Join(string path, string name) => path.Length == 0 ? name : name.Length == 0 ? path : $"{path}.{name}";

    private void Items(string path, IReadOnlyList<XamlValue> before, IReadOnlyList<XamlValue> after, List<PropertyChange> result, (string? Old, string? New) subject)
    {
        if (Keys(before) is { } old && Keys(after) is { } now && old.Count + now.Count > 0)
        {
            foreach (var (key, item) in now) Values(Named(path, key), old.GetValueOrDefault(key), item, result, subject);
            foreach (var (key, item) in old)
                if (!now.ContainsKey(key)) Values(Named(path, key), item, null, result, subject);
            return;
        }
        // One edit in a list must not report every item behind it.
        int start = 0, end = 0, shorter = Math.Min(before.Count, after.Count);
        while (start < shorter && Same(before[start], after[start])) start++;
        while (end < shorter - start && Same(before[^(end + 1)], after[^(end + 1)])) end++;
        bool list = before.Count > 1 || after.Count > 1;
        for (int i = start; i < Math.Max(before.Count, after.Count) - end; i++)
            Values(list ? $"{path}[{i}]" : path, i < before.Count - end ? before[i] : null, i < after.Count - end ? after[i] : null, result, subject);
    }

    private static string Named(string path, string key) => $"{path}[{key}]";

    /// <summary>The entries of a dictionary, which have no order. Null for a list.</summary>
    private static Dictionary<string, XamlValue>? Keys(IReadOnlyList<XamlValue> items)
    {
        if (items.Count > 0 && items[0].Key == null) return null;
        var keys = new Dictionary<string, XamlValue>(StringComparer.Ordinal);
        foreach (var item in items)
            if (item.Key == null || !keys.TryAdd(item.Key.Index, item)) return null;
        return keys;
    }

    private void Values(string path, XamlValue? before, XamlValue? after, List<PropertyChange> result, (string? Old, string? New) subject)
    {
        if (before != null && after != null && (before.Key ?? after.Key) != null) Values(path + " key", before.Key, after.Key, result, default);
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
            if (before is XamlObject removed) Members(Inside(removed), removed.Members, [], result, subject);
            if (after is XamlObject added) Members(Inside(added), [], added.Members, result, subject);
            if (result.Count == count) Whole();

            void Whole() => result.Add(new(path, before is XamlObject left ? TypeOf(left) : before, after is XamlObject right ? TypeOf(right) : after, subject.New, subject.Old));
            // The only text of a list is not the list.
            string Inside(XamlObject value) => both && value.Members is [{ Name: "", Items.Count: 1 }] ? path + "[0]" : path;
        }
        else if (before is XamlText first && after is XamlText second && first.Kind == second.Kind && first.Canonical == second.Canonical)
        {
            if (!SameType(first, second)) result.Add(new(path + " type", first.Type is { } from ? TypeText(from) : null, second.Type is { } to ? TypeText(to) : null));
            if (!first.Namespaces.SequenceEqual(second.Namespaces)) result.Add(new(path + " namespace", Other(first, second), Other(second, first)));

            static XamlText? Other(XamlText one, XamlText other) => Text(one.Namespaces.Except(other.Namespaces, StringComparer.Ordinal).FirstOrDefault() ?? one.Namespaces.FirstOrDefault());
        }
        else if (before == null || after == null || !Same(before, after)) result.Add(new(path, before, after, subject.New, subject.Old));

        void Objects(XamlObject first, XamlObject second)
        {
            if (first.Type.Key != second.Type.Key) result.Add(new(path, TypeOf(first), TypeOf(second)));
            if (first.Annotation != second.Annotation) result.Add(new(Join(path, "Annotation"), Text(first.Annotation), Text(second.Annotation)));
            Members(path, first.Members, second.Members, result, subject);
        }
    }

    internal static XamlText? Text(string? text) => text == null ? null : new(TextKind.Literal, text);
    private static XamlText TypeText(XamlTypeName type) => new(TextKind.Type, type.Text, canonical: type.Key);
    private static XamlText TypeOf(XamlObject value) => TypeText(value.Type);

    // An attribute has no type, because the property has only one. An element for the same property then has this type,
    // so one side without a type is no change.
    private static bool SameType(XamlText before, XamlText after) =>
        before.HasOwnType == after.HasOwnType && (before.Type == null || after.Type == null || before.Type.Key == after.Type.Key);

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
        (XamlText first, XamlText second) => first.Kind == second.Kind && first.Canonical == second.Canonical && first.Namespaces.SequenceEqual(second.Namespaces) && SameType(first, second),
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
            && (Keys(other.Items) is { } first && Keys(member.Items) is { } second ? second.All(entry => Same(first.GetValueOrDefault(entry.Key), entry.Value))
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
            if (Keys(member.Items) is { } entries) hash.Add(entries.Values.Aggregate(0, (all, item) => unchecked(all + Hash(item, known))));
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

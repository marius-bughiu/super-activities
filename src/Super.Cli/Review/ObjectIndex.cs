using System.Globalization;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>
/// The objects of one version, each with the place where the file defines it. A serializer numbers the names that
/// references use, so a name does not say which object it means.
/// </summary>
internal sealed class ObjectIndex
{
    private readonly Dictionary<XamlObject, (XamlObject? Owner, string Name)> _places = [];
    // The hash of an object with everything behind it, and the one that only knows the types of the objects inside.
    private readonly Dictionary<XamlObject, int> _all = [], _own = [], _shared = [];
    private readonly Dictionary<(string Type, int Hash, bool All), int> _counts = [];

    // isNode: Whether the caller can tell this object from others in another way, such as an activity.
    internal ObjectIndex(IReadOnlyList<XamlMember> members, Func<XamlObject, bool> isNode)
    {
        var found = new List<XamlObject>();
        var used = new HashSet<XamlObject>();
        var open = new Stack<(XamlObject? Owner, IReadOnlyList<XamlMember> Members)>([(null, members)]);
        while (open.TryPop(out var place))
            foreach (var member in place.Members)
                for (int i = 0; i < member.Items.Count; i++)
                {
                    if (member.Items[i] is XamlReference { Target: { } target }) used.Add(target);
                    if (member.Items[i] is not XamlObject value) continue;
                    // A variable has a name in its list, and the order there has no meaning.
                    string item = value.Key?.Index ?? value.Text("Name")?.Index ?? i.ToString(CultureInfo.InvariantCulture);
                    if (!_places.TryAdd(value, (place.Owner, $"{member.Key}\n{item}"))) continue;
                    found.Add(value);
                    open.Push((value, value.Members));
                }
        var types = found.ToDictionary(static value => value, static _ => 0);
        foreach (var value in found)
            if (isNode(value) || used.Contains(value)) _all[value] = 0;
        found.RemoveAll(value => isNode(value));
        foreach (var value in found) _own[value] = ValueDiff.Hash(value.Members, types);
        // Each round lets a hash see the objects one reference further, whether the file defines them there or refers to them.
        for (int round = 0; round < 4; round++)
            foreach (var (value, hash) in found.Where(used.Contains).Select(value => (value, ValueDiff.Hash(value.Members, _all))).ToArray()) _all[value] = _shared[value] = hash;
        // An object stands behind the one around it.
        for (int i = found.Count - 1; i >= 0; i--)
            if (!used.Contains(found[i])) _all[found[i]] = ValueDiff.Hash(found[i].Members, _all);
        foreach (var value in found)
            foreach (bool all in (bool[])[true, false]) _counts[Content(value, all)] = _counts.GetValueOrDefault(Content(value, all)) + 1;
    }

    /// <summary>A hash of each object that a reference leads to, for the ones around it. It is the same for a definition and a reference.</summary>
    internal IReadOnlyDictionary<XamlObject, int> Shared => _shared;

    /// <summary>
    /// Whether two objects look the same, and have the same place or no other object like them. Something behind their references
    /// can differ, or the type of a text.
    /// </summary>
    // node: Compares two objects that the caller knows. Null if it knows neither of them.
    internal static bool Resembles(ObjectIndex before, XamlObject first, ObjectIndex after, XamlObject second, Func<XamlObject, XamlObject, bool?> node)
    {
        if (before.Content(first, all: false) != after.Content(second, all: false)) return false;
        foreach (bool all in (bool[])[true, false])
            if (before.Content(first, all) == after.Content(second, all) && before.IsOnly(first, all) && after.IsOnly(second, all)) return true;
        while (before._places.TryGetValue(first, out var old) && after._places.TryGetValue(second, out var now) && old.Name == now.Name)
        {
            if (old.Owner == null || now.Owner == null) return old.Owner == now.Owner;
            (first, second) = (old.Owner, now.Owner);
            if (node(first, second) is { } same) return same;
        }
        return false;
    }

    private bool IsOnly(XamlObject value, bool all) => _counts.GetValueOrDefault(Content(value, all)) < 2;
    private (string Type, int Hash, bool All) Content(XamlObject value, bool all) => (value.Type.Key, (all ? _all : _own).GetValueOrDefault(value), all);
}

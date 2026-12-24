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
    private readonly Dictionary<XamlObject, int> _hashes = [];
    private readonly Dictionary<(string Type, int Hash), int> _counts = [];

    // isNode: Whether the caller can tell this object from others in another way, such as an activity.
    internal ObjectIndex(IReadOnlyList<XamlMember> members, Func<XamlObject, bool> isNode)
    {
        var found = new List<XamlObject>();
        var open = new Stack<(XamlObject? Owner, IReadOnlyList<XamlMember> Members)>([(null, members)]);
        while (open.TryPop(out var place))
            foreach (var member in place.Members)
                for (int i = 0; i < member.Items.Count; i++)
                {
                    if (member.Items[i] is not XamlObject value) continue;
                    // A variable has a name in its list, and the order there has no meaning.
                    string item = value.Key?.Index ?? value.Text("Name")?.Index ?? i.ToString(CultureInfo.InvariantCulture);
                    if (!_places.TryAdd(value, (place.Owner, $"{member.Key}\n{item}"))) continue;
                    found.Add(value);
                    open.Push((value, value.Members));
                }
        // An object comes before the ones inside it.
        for (int i = found.Count - 1; i >= 0; i--)
        {
            _hashes[found[i]] = ValueDiff.Hash(found[i].Members, _hashes);
            if (!isNode(found[i])) _counts[Content(found[i])] = _counts.GetValueOrDefault(Content(found[i])) + 1;
        }
    }

    /// <summary>
    /// Whether two objects are the same one, such as a variable, the item of a loop or shared settings. They have the same
    /// content, and the same place or no other object like them.
    /// </summary>
    // node: Compares two objects that the caller knows. Null if it knows neither of them.
    internal static bool Same(ObjectIndex before, XamlObject first, ObjectIndex after, XamlObject second, Func<XamlObject, XamlObject, bool?> node)
    {
        if (before.Content(first) != after.Content(second)) return false;
        if (before.IsOnly(first) && after.IsOnly(second)) return true;
        while (before._places.TryGetValue(first, out var old) && after._places.TryGetValue(second, out var now) && old.Name == now.Name)
        {
            if (old.Owner == null || now.Owner == null) return old.Owner == now.Owner;
            (first, second) = (old.Owner, now.Owner);
            if (node(first, second) is { } same) return same;
        }
        return false;
    }

    private bool IsOnly(XamlObject value) => _counts.GetValueOrDefault(Content(value)) < 2;
    private (string Type, int Hash) Content(XamlObject value) => (value.Type.Key, _hashes.TryGetValue(value, out int hash) ? hash : ValueDiff.Hash(value.Members));
}

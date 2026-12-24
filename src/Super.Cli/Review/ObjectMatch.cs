using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>
/// Whether two references lead to the same object, such as a variable, the item of a loop or shared settings. The objects
/// have the same content, also behind their own references, and the same place or no other object like them.
/// </summary>
// isNode: Whether an object is an activity or a step. sameNode: Compares two of them. Null if neither object is one.
internal sealed class ObjectMatch(IReadOnlyList<XamlMember> before, IReadOnlyList<XamlMember> after, Func<XamlObject, bool> isNode, Func<XamlObject, XamlObject, bool?> sameNode)
{
    private readonly Dictionary<(XamlObject, XamlObject), bool> _known = [];
    private ObjectIndex? _before, _after;

    /// <summary>Whether only a type, an annotation or an object behind a reference can differ.</summary>
    internal bool Resembles(XamlObject first, XamlObject second) =>
        sameNode(first, second) == null && ObjectIndex.Resembles(_before ??= new(before, isNode), first, _after ??= new(after, isNode), second, sameNode);

    internal bool Same(XamlReference first, XamlReference second) => Same(first, second, (one, other) =>
        _known.TryGetValue((one, other), out bool known) ? known : Compare(one, other));

    private bool Same(XamlReference first, XamlReference second, Func<XamlObject, XamlObject, bool> objects) =>
        first.Target is { } one && second.Target is { } other ? sameNode(one, other) ?? objects(one, other) : first.Target == second.Target && first.Name == second.Name;

    // Objects can refer to each other in a circle. They are the same unless one of them differs. So this first collects all
    // pairs behind the references, and then passes each difference on to the pairs that refer to it.
    private bool Compare(XamlObject first, XamlObject second)
    {
        var users = new Dictionary<(XamlObject, XamlObject), List<(XamlObject, XamlObject)>>();
        var open = new Stack<(XamlObject First, XamlObject Second)>();
        var different = new Stack<(XamlObject, XamlObject)>();
        Visit((first, second));
        while (open.TryPop(out var pair))
        {
            var values = new ValueDiff((old, now) => Same(old, now, (one, other) => Follow(pair, (one, other))));
            if (pair.First.Annotation != pair.Second.Annotation || !values.Same(pair.First.Members, pair.Second.Members)) different.Push(pair);
        }
        while (different.TryPop(out var pair))
        {
            if (!users.Remove(pair, out var list)) continue;
            _known[pair] = false;
            foreach (var user in list) different.Push(user);
        }
        foreach (var pair in users.Keys) _known[pair] = true;
        return _known[(first, second)];

        bool Follow((XamlObject, XamlObject) user, (XamlObject, XamlObject) pair)
        {
            if (_known.TryGetValue(pair, out bool known)) return known;
            if (!users.ContainsKey(pair)) Visit(pair);
            users[pair].Add(user);
            return true;
        }

        void Visit((XamlObject First, XamlObject Second) pair)
        {
            users[pair] = [];
            if (Resembles(pair.First, pair.Second)) open.Push(pair);
            else different.Push(pair);
        }
    }
}

using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// Edits one private copy of a document. A failure is an InvalidOperationException without document content.
internal sealed class JsonEditor(JToken root)
{
    internal JToken Root { get; private set; } = root;

    internal JToken? Find(string[] path) => JsonPointer.Find(Root, path);

    /// <summary>RFC 6902 add. Sets an object member, inserts into an array or replaces the document.</summary>
    internal void Add(string[] path, JToken value)
    {
        if (path.Length == 0) Root = value;
        else if (Parent(path) is JArray list) list.Insert(Position(list, path[^1], appendAllowed: true), value);
        else Member(path)[path[^1]] = value;
    }

    /// <summary>Replaces an existing value.</summary>
    internal void Replace(string[] path, JToken value)
    {
        if (path.Length == 0) Root = value;
        else if (Parent(path) is JArray list) list[Position(list, path[^1], appendAllowed: false)] = value;
        else (Member(path).Property(path[^1]) ?? throw Missing()).Value = value;
    }

    /// <summary>Removes an existing value and returns it.</summary>
    internal JToken Remove(string[] path)
    {
        if (path.Length == 0) throw new InvalidOperationException("the whole document cannot be removed.");
        if (Parent(path) is JArray list)
        {
            var index = Position(list, path[^1], appendAllowed: false);
            var item = list[index];
            list.RemoveAt(index);
            return item;
        }
        var property = Member(path).Property(path[^1]) ?? throw Missing();
        var value = property.Value;
        property.Remove();
        // Release the value from the removed property. Adding an attached token would copy it.
        property.Value = JValue.CreateNull();
        return value;
    }

    /// <summary>Sets a member or an array item. An existing item is replaced and the position after the last one appends.</summary>
    internal void Set(string[] path, JToken value, bool createParents)
    {
        if (path.Length > JsonInput.MaxDepth)
            throw new InvalidOperationException($"the target is below {JsonInput.MaxDepth} levels.");
        if (createParents)
        {
            for (var length = 0; length < path.Length - 1; length++)
            {
                var parent = path[..(length + 1)];
                if (Find(parent) is null && Find(path[..length]) is JObject map) map[path[length]] = new JObject();
            }
        }
        if (path.Length > 0 && Parent(path) is JArray list && Position(list, path[^1], appendAllowed: true) < list.Count)
            Replace(path, value);
        else Add(path, value);
    }

    /// <summary>RFC 7396. Returns the target after applying a merge patch to it.</summary>
    internal static JToken Merge(JToken? target, JToken patch)
    {
        if (patch is not JObject changes) return patch.DeepClone();
        var result = target as JObject ?? new JObject();
        foreach (var change in changes.Properties())
        {
            // Json.NET stores a String variable without a value as a String token with a null.
            if (change.Value is JValue { Value: null }) result.Remove(change.Name);
            else
            {
                var current = result.Property(change.Name)?.Value;
                var merged = Merge(current, change.Value);
                // Assigning a value that is already in place would copy the whole subtree.
                if (!ReferenceEquals(current, merged)) result[change.Name] = merged;
            }
        }
        return result;
    }

    private JToken Parent(string[] path) => JsonPointer.Find(Root, path.SkipLast(1)) ??
        throw new InvalidOperationException("the parent of the target does not exist.");

    private JObject Member(string[] path) => Parent(path) as JObject ??
        throw new InvalidOperationException("the parent of the target is neither an object nor an array.");

    private static int Position(JArray list, string name, bool appendAllowed)
    {
        if (appendAllowed && name == "-") return list.Count;
        if (!JsonPointer.TryIndex(name, out var index))
            throw new InvalidOperationException("an array needs a position such as 0 at the end of the pointer.");
        if (index > list.Count || (index == list.Count && !appendAllowed))
            throw new InvalidOperationException($"the array has {list.Count} items, so the position is out of range.");
        return index;
    }

    private static InvalidOperationException Missing() => new("the target does not exist.");
}

using System.Text.Json;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>An application, a version, a screen or an element with its descriptor.</summary>
// id: The ID in the file. A copied folder repeats it.
internal sealed class RepositoryObject(string id, string folder, string type, string name, RepositoryObject? parent, IReadOnlyList<XamlMember> properties)
{
    internal string Id => id;
    internal string Folder => folder;
    internal string Type => type;
    internal string Name => name;
    internal RepositoryObject? Parent => parent;
    /// <summary>The names of the objects around this one, from the outside to the inside.</summary>
    internal IReadOnlyList<string> Container { get; } = parent == null ? [] : [.. parent.Container, parent.Name];
    internal IReadOnlyList<XamlMember> Properties => properties;
    internal int Content { get; } = ValueDiff.Hash(properties);
}

/// <summary>
/// The Object Repository of a project. Each object is a folder in .objects with a .metadata file, and its
/// descriptor is in .data. UiPath does not document these files, so unknown values stay visible.
/// </summary>
internal static class ObjectRepository
{
    // No member of a file has a space in its name.
    private const string TypeSuffix = " type";
    // Bookkeeping that changes with every save, or that follows from the place of the object.
    private static readonly HashSet<string> Bookkeeping = new(StringComparer.Ordinal)
    {
        "Reference", "ParentRef", "Created", "CreatedBy", "Updated", "UpdatedBy"
    };

    // files: The path below .objects and the text of each file.
    internal static List<RepositoryObject> Read(IReadOnlyDictionary<string, string> files)
    {
        var metadata = files.Where(file => file.Key == ".metadata" || file.Key.EndsWith("/.metadata", StringComparison.Ordinal))
            .ToDictionary(file => Folder(file.Key), file => JsonValues.Read(file.Value), StringComparer.Ordinal);
        var contents = files.Where(file => !file.Key.EndsWith(".metadata", StringComparison.Ordinal))
            .Select(file => (Place: Place(file.Key), file.Value)).ToLookup(file => file.Place.Owner, file => (file.Place.Kind, file.Value), StringComparer.Ordinal);
        var objects = new Dictionary<string, RepositoryObject>(StringComparer.Ordinal);
        // A parent comes before its children. A folder without a .metadata file is an object too, or its changes would be invisible.
        var folders = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string path in metadata.Keys.Concat(contents.Select(group => group.Key)))
            for (string folder = path; folders.Add(folder) && folder.Length > 0;) folder = Folder(folder);
        if (!metadata.ContainsKey("") && !contents.Contains("")) folders.Remove("");
        foreach (string folder in folders)
        {
            RepositoryObject? parent = null;
            for (string up = Folder(folder); up.Length > 0 && parent == null; up = Folder(up)) parent = objects.GetValueOrDefault(up);
            var data = metadata.GetValueOrDefault(folder) ?? JsonValues.NewObject();
            // Two parts of a damaged object can have the same name. An object collects both.
            var properties = JsonValues.NewObject();
            foreach (var member in data.Members.Where(member => !IsKnown(member)).Concat(contents[folder].OrderBy(file => file.Kind, StringComparer.Ordinal).SelectMany(file => Descriptor(file.Kind, file.Value))))
                properties.Add(member.Key, member.Name).Items.AddRange(member.Items);
            objects[folder] = new(Text(data, "Id") ?? folder, folder, Text(data, "Type") ?? "object", Text(data, "Name") ?? Text(data, "Type") ?? folder, parent, properties.Members);
        }
        return [.. objects.Values];

        // The ID, the name and the type have their own place in the report, but only as a text.
        static bool IsKnown(XamlMember member) => Bookkeeping.Contains(member.Key)
            || member.Key is "Id" or "Name" or "Type" && member.Items is [XamlText { Type.Key: "string", Text.Length: > 0 }];
        static string Folder(string path) => path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : "";
        static string? Text(XamlObject data, string name) => data.Text(name) is { Text.Length: > 0 } text ? text.Text : null;
        // The object that a descriptor belongs to, and the kind of data, such as ObjectRepositoryTargetData.
        static (string Owner, string Kind) Place(string path)
        {
            const string data = "/.data/", file = "/.content";
            int at = ("/" + path).IndexOf(data, StringComparison.Ordinal);
            return at < 0 ? (Folder(path), "content") : (path[..Math.Max(0, at - 1)], ("/" + path)[(at + data.Length - 1)..^file.Length].TrimStart('/'));
        }
    }

    private static IEnumerable<XamlMember> Descriptor(string kind, string text)
    {
        if (!text.AsSpan().TrimStart().StartsWith("<"))
        {
            var plain = new XamlMember(kind, kind);
            plain.Items.Add(new XamlText(TextKind.Literal, text.Trim()));
            yield return plain;
            yield break;
        }
        var root = XamlObjectReader.Read(text);
        var type = new XamlMember(kind + TypeSuffix, kind + TypeSuffix);
        type.Items.Add(new XamlText(TextKind.Type, root.Type.Text, canonical: root.Type.Key));
        yield return type;
        foreach (var member in root.Members)
        {
            if (member.Key == "Reference") continue;
            if (member.Key != "Data" || member.Items.Any(item => item.Key == null))
            {
                yield return Renamed(member, $"{kind}.{member.Key}", member.Name);
                continue;
            }
            // The names inside the data are what a reader knows, such as TargetAnchorable.
            foreach (var item in member.Items)
            {
                // A picture of the element for the designer is a reference to a file.
                if (item is XamlObject target && target.Member(XamlObject.Content) is { } content)
                {
                    content.Items.RemoveAll(entry => entry is XamlObject { Type.Key: "{}imageRef" } image && XamlObjectReader.IsCapture(image.Text("attrName")?.Text));
                    target.RemoveEmpty();
                }
                var part = new XamlMember($"{kind}.{item.Key!.Index}", item.Key.Text);
                item.Key = null;
                part.Items.Add(item);
                yield return part;
            }
        }

        static XamlMember Renamed(XamlMember member, string key, string name)
        {
            var result = new XamlMember(key, name);
            result.Items.AddRange(member.Items);
            return result;
        }
    }

    internal static List<ItemChange> Compare(IReadOnlyList<RepositoryObject> before, IReadOnlyList<RepositoryObject> after)
    {
        var changes = new List<ItemChange>();
        var (old, matched) = (new Dictionary<RepositoryObject, RepositoryObject>(), new HashSet<RepositoryObject>());
        // A copied folder repeats the ID of each object in it. The one in the same folder is the original, then the one with
        // the same content. Every object has one partner at most, so a missing or an additional copy stays visible.
        Pair(item => (item.Id, item.Folder, item.Content, item.Name));
        Pair(item => (item.Id, item.Folder));
        Pair(item => (item.Id, item.Parent?.Id, item.Content, item.Name));
        Pair(item => (item.Id, item.Content, item.Name));
        Pair(item => (item.Id, item.Parent?.Id));
        Pair(item => item.Id);
        foreach (var item in after)
        {
            var match = old.GetValueOrDefault(item);
            var properties = Compared(match?.Properties ?? [], item.Properties);
            bool moved = match != null && (match.Parent != null || item.Parent != null) && (item.Parent == null || match.Parent == null || old.GetValueOrDefault(item.Parent) != match.Parent);
            bool renamed = match != null && match.Name != item.Name;
            if (match != null && match.Type != item.Type) properties.Insert(0, new("Type", ValueDiff.Text(match.Type), ValueDiff.Text(item.Type)));
            if (match != null && !moved && !renamed && properties.Count == 0) continue;
            changes.Add(new(match == null ? ChangeKind.Added : moved ? ChangeKind.Moved : renamed ? ChangeKind.Renamed : ChangeKind.Changed, ItemKind.Object, item.Name)
            {
                Type = item.Type, OldName = renamed ? match!.Name : null, Container = item.Container, OldContainer = moved ? match!.Container : [], Properties = properties
            });
        }
        foreach (var item in before)
            if (!matched.Contains(item))
                changes.Add(new(ChangeKind.Removed, ItemKind.Object, item.Name) { Type = item.Type, Container = item.Container, Properties = Compared(item.Properties, []) });
        return changes;

        // A new or removed descriptor normally has the type that its name says.
        static List<PropertyChange> Compared(IReadOnlyList<XamlMember> old, IReadOnlyList<XamlMember> now)
        {
            var objects = new ObjectMatch(new(old, static _ => false), new(now, static _ => false), static (_, _) => null);
            var result = new ValueDiff(objects.Same, objects.Resembles, new([old, now], static _ => false)).Compare(old, now);
            result.RemoveAll(change => (change.Before == null || change.After == null) && (change.Before ?? change.After) is XamlText { Kind: TextKind.Type } type && change.Name == type.Text + TypeSuffix);
            return result;
        }

        void Pair<TKey>(Func<RepositoryObject, TKey> key) where TKey : notnull
        {
            var open = before.Where(item => !matched.Contains(item)).GroupBy(key).ToDictionary(group => group.Key, group => new Queue<RepositoryObject>(group));
            foreach (var item in after)
            {
                if (old.ContainsKey(item) || !open.TryGetValue(key(item), out var queue) || !queue.TryDequeue(out var match)) continue;
                old[item] = match;
                matched.Add(match);
            }
        }
    }
}

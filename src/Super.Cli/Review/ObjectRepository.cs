using System.Text.Json;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>An application, a version, a screen or an element with its descriptor.</summary>
internal sealed record RepositoryObject(string Key, string Type, string Name, string Parent, IReadOnlyList<string> Container, IReadOnlyList<XamlMember> Properties);

/// <summary>
/// The Object Repository of a project. Each object is a folder in .objects with a .metadata file, and its
/// descriptor is in .data. UiPath does not document these files, so unknown values stay visible.
/// </summary>
internal static class ObjectRepository
{
    // Bookkeeping that changes with every save, or that follows from the place of the object.
    private static readonly HashSet<string> Bookkeeping = new(StringComparer.Ordinal)
    {
        "Id", "Name", "Type", "Reference", "ParentRef", "Created", "CreatedBy", "Updated", "UpdatedBy"
    };

    // files: The path below .objects and the text of each file.
    internal static List<RepositoryObject> Read(IReadOnlyDictionary<string, string> files)
    {
        var metadata = files.Where(file => file.Key == ".metadata" || file.Key.EndsWith("/.metadata", StringComparison.Ordinal))
            .ToDictionary(file => Folder(file.Key), file => JsonValues.Read(file.Value), StringComparer.Ordinal);
        var contents = files.Where(file => file.Key.Contains(".data/", StringComparison.Ordinal))
            .ToLookup(file => file.Key[..file.Key.IndexOf(".data/", StringComparison.Ordinal)].TrimEnd('/'), StringComparer.Ordinal);
        var objects = new List<RepositoryObject>();
        foreach (var (folder, data) in metadata.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var parents = new List<string>();
            string parent = "";
            for (string up = Folder(folder); up.Length > 0; up = Folder(up))
                if (metadata.TryGetValue(up, out var above))
                {
                    if (parent.Length == 0) parent = Id(above, up);
                    parents.Add(Text(above, "Name") ?? up);
                }
            parents.Reverse();
            var properties = data.Members.Where(member => !Bookkeeping.Contains(member.Key)).ToList();
            foreach (var file in contents[folder].OrderBy(file => file.Key, StringComparer.Ordinal)) properties.AddRange(Descriptor(file.Key, file.Value));
            objects.Add(new(Id(data, folder), Text(data, "Type") ?? "object", Text(data, "Name") ?? Text(data, "Type") ?? folder, parent, parents, properties));
        }
        return objects;

        static string Folder(string path) => path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : "";
        static string? Text(XamlObject data, string name) => data.Text(name) is { Text.Length: > 0 } text ? text.Text : null;
        static string Id(XamlObject data, string folder) => Text(data, "Id") ?? folder;
    }

    private static IEnumerable<XamlMember> Descriptor(string path, string text)
    {
        string kind = path.Split('/')[^2];
        if (!text.AsSpan().TrimStart().StartsWith("<"))
        {
            var plain = new XamlMember(kind, kind);
            plain.Items.Add(new XamlText(TextKind.Literal, text.Trim()));
            yield return plain;
            yield break;
        }
        foreach (var member in XamlObjectReader.Read(text).Members)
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
                    content.Items.RemoveAll(entry => entry is XamlObject { Type.Text: "imageRef" } image && XamlObjectReader.IsCapture(image.Text("attrName")?.Text));
                    if (content.Items.Count == 0) target.Remove(XamlObject.Content);
                }
                var part = new XamlMember($"{kind}.{item.Key!.Canonical}", item.Key.Text);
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
        var values = new ValueDiff(static (first, second) => first.Name == second.Name);
        var old = new Dictionary<string, RepositoryObject>(StringComparer.Ordinal);
        foreach (var item in before) old.TryAdd(item.Key, item);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in after)
        {
            // A copied folder can repeat an ID. The second one is new.
            var match = seen.Add(item.Key) ? old.GetValueOrDefault(item.Key) : null;
            var properties = values.Compare(match?.Properties ?? [], item.Properties);
            bool moved = match != null && match.Parent != item.Parent, renamed = match != null && match.Name != item.Name;
            if (match != null && match.Type != item.Type) properties.Insert(0, new("Type", ValueDiff.Text(match.Type), ValueDiff.Text(item.Type)));
            if (match != null && !moved && !renamed && properties.Count == 0) continue;
            changes.Add(new(match == null ? ChangeKind.Added : moved ? ChangeKind.Moved : renamed ? ChangeKind.Renamed : ChangeKind.Changed, ItemKind.Object, item.Name)
            {
                Type = item.Type, OldName = renamed ? match!.Name : null, Container = item.Container, OldContainer = moved ? match!.Container : [], Properties = properties
            });
        }
        foreach (var item in before)
            if (!seen.Contains(item.Key))
                changes.Add(new(ChangeKind.Removed, ItemKind.Object, item.Name) { Type = item.Type, Container = item.Container, Properties = values.Compare(item.Properties, []) });
        return changes;
    }
}

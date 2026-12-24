using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>Compares two versions of project.json.</summary>
internal static class ProjectDiff
{
    // before: Null for a new project, which only lists its dependencies.
    internal static List<ItemChange> Compare(string? before, string after)
    {
        var old = before == null ? JsonValues.NewObject() : JsonValues.Read(before);
        var now = JsonValues.Read(after);
        var values = new ValueDiff(static (_, _) => false);
        var changes = values.Compare(Dependencies(old), Dependencies(now))
            .Select(change => new ItemChange(Kind(change), ItemKind.Dependency, change.Name) { Properties = [change with { Name = "Version" }] }).ToList();
        if (before == null) return changes;
        // The report has each dependency already. Their object stays, because another kind of value can replace it.
        foreach (var project in (XamlObject[])[old, now])
            if (JsonValues.ObjectIn(project, "dependencies") != null) project.Member("dependencies")!.Items[0] = JsonValues.NewObject();
        changes.AddRange(values.Compare(old.Members, now.Members)
            .Select(change => new ItemChange(Kind(change), ItemKind.Setting, change.Name) { Properties = [change with { Name = "Value", Targets = [.. change.Targets, change.Name] }] }));
        return changes;

        static IReadOnlyList<XamlMember> Dependencies(XamlObject project) => JsonValues.ObjectIn(project, "dependencies")?.Members ?? [];
        static ChangeKind Kind(PropertyChange change) => change.Before == null ? ChangeKind.Added : change.After == null ? ChangeKind.Removed : ChangeKind.Changed;
    }
}

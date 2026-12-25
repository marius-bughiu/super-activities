using NuGet.Versioning;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>Compares two versions of project.json.</summary>
internal static class ProjectDiff
{
    // before: Null for a new project, which only lists its dependencies.
    internal static List<ItemChange> Compare(string? before, string after)
    {
        var old = before == null ? JsonValues.NewObject() : Read(before);
        var now = Read(after);
        var values = new ValueDiff(static (_, _) => false);
        var changes = values.Compare(Dependencies(old), Dependencies(now))
            .Select(change => new ItemChange(Kind(change), ItemKind.Dependency, change.Name) { Properties = [change with { Name = "Version", Targets = [.. change.Targets, .. Targets(change)] }] }).ToList();
        if (before == null) return changes;
        // The report has each dependency already. Their object stays, because another kind of value can replace it.
        foreach (var project in (XamlObject[])[old, now])
            if (JsonValues.ObjectIn(project, "dependencies") != null) project.Member("dependencies")!.Items[0] = JsonValues.NewObject();
        changes.AddRange(values.Compare(old.Members, now.Members)
            .Select(change => new ItemChange(Kind(change), ItemKind.Setting, change.Name) { Properties = [change with { Name = "Value", Targets = [.. change.Targets, change.Name] }] }));
        return changes;

        static IReadOnlyList<XamlMember> Dependencies(XamlObject project) => JsonValues.ObjectIn(project, "dependencies")?.Members ?? [];
        static ChangeKind Kind(PropertyChange change) => change.Before == null ? ChangeKind.Added : change.After == null ? ChangeKind.Removed : ChangeKind.Changed;
        static string[] Targets(PropertyChange change) =>
            new[] { change.Before, change.After }.All(value => value == null || value is XamlText { Verbatim: { } text } && IsVersion(text)) ? [] : [change.Name];
    }

    private static XamlObject Read(string text)
    {
        var project = JsonValues.Read(text);
        // Entry points and test cases belong to a file. Any other list can have an order that matters.
        JsonValues.SetKeys(project, "entryPoints", "filePath");
        if (JsonValues.ObjectIn(project, "designOptions") is { } options) JsonValues.SetKeys(options, "fileInfoCollection", "fileName");
        return project;
    }

    /// <summary>
    /// Whether the text of a dependency is a version or a range. It is no secret then, although a package can have a name such as
    /// Azure.Security.KeyVault.Secrets. Any other text under such a name can be one.
    /// </summary>
    internal static bool IsVersion(string text) => text.Contains('.') && VersionRange.TryParse(text, out _);
}

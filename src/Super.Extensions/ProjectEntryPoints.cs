using System.Text.Json;
using UiPath.Studio.Analyzer.Models;

namespace Super.Extensions;

internal static class ProjectEntryPoints
{
    private static string? ProjectDirectory(IProjectSummary project)
    {
        if (project.Directory is { Length: > 0 } directory && Path.IsPathFullyQualified(directory)) return directory;
        return project.ProjectFilePath is { } path && Path.IsPathFullyQualified(path) ? Path.GetDirectoryName(path) : null;
    }

    internal static bool Includes(IProjectSummary project, string? workflowPath)
    {
        var path = Relative(workflowPath, ProjectDirectory(project));
        return path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) && Read(project).Contains(path);
    }

    internal static HashSet<string> Read(IProjectSummary project)
    {
        var directory = ProjectDirectory(project);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            var relative = Relative(path, directory);
            if (relative.Length > 0) paths.Add(relative);
        }

        // The CLI's project-level callback can expose an empty EntryPoints list even
        // when the workflow-level summary includes every entry from project.json.
        using var manifest = Manifest(directory);
        var root = manifest?.RootElement ?? default;
        Add(Text(root, "main") ?? project.EntryPointName);
        foreach (var path in project.EntryPoints ?? Array.Empty<string>()) Add(path);
        foreach (var path in project.TestCases ?? Array.Empty<string>()) Add(path);
        if (Property(root, "entryPoints") is { ValueKind: JsonValueKind.Array } entries)
            foreach (var entry in entries.EnumerateArray()) Add(Text(entry, "filePath"));
        var design = Property(root, "designOptions");
        if (Property(design, "fileInfoCollection") is { ValueKind: JsonValueKind.Array } cases)
        {
            foreach (var item in cases.EnumerateArray())
            {
                if (Text(item, "templateType") != null) continue;
                if (!string.IsNullOrWhiteSpace(Text(item, "testCaseId")))
                    Add(Text(item, "fileName"));
            }
        }
        return paths;
    }

    private static JsonDocument? Manifest(string? directory)
    {
        if (directory == null) return null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(directory, "project.json"));
            return JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Unsaved or unavailable manifests still have the Studio model.
            return null;
        }
    }

    private static JsonElement Property(JsonElement owner, string key) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(key, out var value) ? value : default;

    private static string? Text(JsonElement owner, string key) =>
        Property(owner, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string Relative(string? path, string? directory)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var normalized = path.Replace('\\', '/');
        if (!string.IsNullOrEmpty(directory))
        {
            var prefix = directory.Replace('\\', '/').TrimEnd('/') + "/";
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) normalized = normalized[prefix.Length..];
        }
        if (normalized.StartsWith('/') || normalized.Contains(':')) return "";

        var parts = new List<string>();
        foreach (var part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part != "..") parts.Add(part);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else return "";
        }
        return string.Join('/', parts);
    }
}

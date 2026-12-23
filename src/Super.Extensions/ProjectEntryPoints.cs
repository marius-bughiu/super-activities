using static Super.Shared.ManifestEntries;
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
        foreach (var path in Workflows(root)) Add(path);
        return paths;
    }

    private static JsonDocument? Manifest(string? directory)
    {
        if (directory == null) return null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(directory, "project.json"));
            return JsonDocument.Parse(stream, Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Unsaved or unavailable manifests still have the Studio model.
            return null;
        }
    }
}

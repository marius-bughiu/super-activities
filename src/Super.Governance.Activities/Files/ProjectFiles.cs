using System.Text.Json;
using System.Xml;
using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Reads the project folder from inside Studio or the CLI. Every walk and read has a fixed limit,
// links are never followed and nothing is written.
internal static class ProjectFiles
{
    internal const int MaxFiles = 500;
    internal const int MaxBytes = 2 * 1024 * 1024;
    internal const int MaxTotal = 32 * 1024 * 1024;
    internal const int MaxFolders = 2000;

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".json", ".config", ".settings", ".xml", ".yaml", ".yml", ".ini", ".env", ".properties", ".toml", ".pem", ".key" };

    // Generated or private to a machine. Studio leaves these folders out of the package.
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { ".local", ".git", ".objects", ".screenshots", ".tmh", ".nuget", ".vs", "node_modules", "bin", "obj" };

    // ExcludedLoggedData holds the reserved words that keep an activity out of Verbose logs.
    internal sealed record Manifest(bool IsPortable, IReadOnlyList<string> ExcludedLoggedData);

    internal static string? Folder(IProjectSummary? project)
    {
        if (project?.Directory is { Length: > 0 } directory && Path.IsPathFullyQualified(directory))
            return directory;
        return project?.ProjectFilePath is { } file && Path.IsPathFullyQualified(file) ? Path.GetDirectoryName(file) : null;
    }

    // Settings from project.json that the analyzer model does not expose, or null if it cannot be read.
    internal static Manifest? ReadManifest(IProjectSummary? project)
    {
        if (Folder(project) is not { } folder)
            return null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(folder, "project.json"));
            using var document = JsonDocument.Parse(stream, ManifestEntries.Options);
            var excluded = ManifestEntries.Property(ManifestEntries.Property(document.RootElement, "runtimeOptions"), "excludedLoggedData");
            return new(ManifestEntries.Text(document.RootElement, "targetFramework") == "Portable", excluded.ValueKind == JsonValueKind.Array
                ? excluded.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
                : ["Private:*", "*password*"]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    // Configuration files in a stable order, with paths relative to the project. A missing file
    // is the first one or the first folder past a limit.
    internal static IEnumerable<(FileInfo? File, string Path)> Configuration(string folder)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(folder));
        int folders = 0, files = 0;
        long bytes = 0;
        string Relative(FileSystemInfo item) => Path.GetRelativePath(folder, item.FullName).Replace('\\', '/');
        while (pending.TryPop(out var current))
        {
            if (++folders > MaxFolders)
            {
                yield return (null, Relative(current));
                yield break;
            }
            foreach (var file in current.EnumerateFiles("*", options).OrderBy(file => file.Name, StringComparer.Ordinal))
            {
                if (!IsConfiguration(file.Name))
                    continue;
                bool limit = ++files > MaxFiles || (bytes += Math.Min(file.Length, MaxBytes)) > MaxTotal;
                yield return (limit ? null : file, Relative(file));
                if (limit)
                    yield break;
            }
            foreach (var child in current.EnumerateDirectories("*", options).OrderByDescending(child => child.Name, StringComparer.Ordinal))
                if (!Skipped.Contains(child.Name))
                    pending.Push(child);
        }
    }

    // Values of one configuration file, or null if it cannot be read. A longer text file is
    // read up to the limit. Half a workbook is useless, so a larger one counts as unreadable.
    internal static List<FileEntry>? Read(FileInfo file)
    {
        try
        {
            // Excel keeps an open workbook locked for writing, and that is when people analyze.
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (IsWorkbook(file.Name))
                return stream.Length > MaxBytes ? null : WorkbookText.Read(stream);
            using var reader = new StreamReader(stream);
            var text = new char[Math.Min(stream.Length, MaxBytes)];
            return ConfigurationText.Read(file.Name, new(text, 0, reader.ReadBlock(text)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
        {
            return null;
        }
    }

    // Input and output data is often a large workbook. Only a configuration workbook counts.
    private static bool IsConfiguration(string name) => Extensions.Contains(Path.GetExtension(name))
        || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)
        || IsWorkbook(name) && (name.Contains("config", StringComparison.OrdinalIgnoreCase) || name.Contains("settings", StringComparison.OrdinalIgnoreCase))
            && !name.StartsWith("~$", StringComparison.Ordinal);

    internal static bool IsWorkbook(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".xlsx" or ".xlsm";
}

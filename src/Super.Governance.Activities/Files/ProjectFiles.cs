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
    // Files of any kind and folders. A project can sit next to a large amount of data.
    internal const int MaxEntries = 10_000;

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".json", ".config", ".settings", ".xml", ".yaml", ".yml", ".ini", ".env", ".properties", ".toml", ".pem", ".key" };

    // Generated or private to a machine. Studio leaves these folders out of the package.
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { ".local", ".git", ".objects", ".screenshots", ".tmh", ".nuget", ".vs", "node_modules", "bin", "obj" };

    // ExcludedLoggedData holds the reserved words that keep an activity out of Verbose logs.
    // Dependencies has the version range of each package.
    internal sealed record Manifest(string Name, bool IsPortable, IReadOnlyList<string> ExcludedLoggedData,
        IReadOnlyList<KeyValuePair<string, string>> Dependencies);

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
            if (stream.Length > MaxBytes)
                return null;
            using var document = JsonDocument.Parse(stream, ManifestEntries.Options);
            var excluded = ManifestEntries.Property(ManifestEntries.Property(document.RootElement, "runtimeOptions"), "excludedLoggedData");
            var dependencies = ManifestEntries.Property(document.RootElement, "dependencies");
            return new(ManifestEntries.Text(document.RootElement, "name") ?? "", ManifestEntries.Text(document.RootElement, "targetFramework") == "Portable", excluded.ValueKind == JsonValueKind.Array
                ? excluded.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
                : ["Private:*", "*password*"],
                dependencies.ValueKind == JsonValueKind.Object ? dependencies.EnumerateObject().Where(item => item.Value.ValueKind == JsonValueKind.String)
                    .Select(item => KeyValuePair.Create(item.Name, item.Value.GetString()!)).ToArray() : []);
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
        int folders = 0, files = 0, entries = 0;
        long bytes = 0;
        string Relative(FileSystemInfo item) => Path.GetRelativePath(folder, item.FullName).Replace('\\', '/');
        while (pending.TryPop(out var current))
        {
            if (++folders > MaxFolders)
            {
                yield return (null, Relative(current));
                yield break;
            }
            // Only what is worth reading is kept and sorted, so the size of a folder does not matter.
            var configuration = new List<FileInfo>();
            var children = new List<DirectoryInfo>();
            FileSystemInfo? rest = null;
            foreach (var entry in current.EnumerateFileSystemInfos("*", options))
                if (++entries > MaxEntries)
                {
                    rest = entry;
                    break;
                }
                else if (entry is DirectoryInfo child && !Skipped.Contains(child.Name))
                    children.Add(child);
                else if (entry is FileInfo candidate && IsConfiguration(candidate.Name))
                    configuration.Add(candidate);
            foreach (var file in configuration.OrderBy(file => file.Name, StringComparer.Ordinal))
            {
                bool limit = ++files > MaxFiles || (bytes += Math.Min(file.Length, MaxBytes)) > MaxTotal;
                yield return (limit ? null : file, Relative(file));
                if (limit)
                    yield break;
            }
            if (rest is not null)
            {
                yield return (null, Relative(rest));
                yield break;
            }
            foreach (var child in children.OrderByDescending(child => child.Name, StringComparer.Ordinal))
                pending.Push(child);
        }
    }

    // Values of one configuration file, or null if it cannot be read. A longer text file is
    // read up to the limit. Half a workbook is useless, so a larger one counts as unreadable.
    internal static List<FileEntry>? Read(FileInfo file, SecretScanner names)
    {
        try
        {
            // Excel keeps an open workbook locked for writing, and that is when people analyze.
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (IsWorkbook(file.Name))
                return stream.Length > MaxBytes ? null : WorkbookText.Read(stream);
            using var reader = new StreamReader(stream);
            var text = new char[Math.Min(stream.Length, MaxBytes)];
            return ConfigurationText.Read(file.Name, new(text, 0, reader.ReadBlock(text)), names);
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

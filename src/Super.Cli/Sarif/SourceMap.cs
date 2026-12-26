using System.Xml;
using System.Xml.Linq;

namespace Super.Cli.Sarif;

internal sealed record SourceLocation(string Uri, int Line, int Column, int EndColumn, string Kind, string? IdRef);

internal sealed class SourceMap
{
    private readonly string _project;
    private readonly string _repository;
    private readonly Dictionary<string, ActivityIndex> _files = new(StringComparer.Ordinal);

    internal SourceMap(string project, string? repository)
    {
        string path = Path.GetFullPath(project);
        if (Directory.Exists(path)) path = Path.Combine(path, "project.json");
        string name = Path.GetFileName(path);
        if (!IsManifest(name)) throw new InvalidDataException("Expected a project folder or project.json.");
        _project = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(path)!);
        _repository = repository == null ? _project : Path.GetFullPath(repository);
        SourceFile.RequireOrdinaryPath(_repository);
        CheckPath(path);
        // Windows and macOS open a file under any case. A report needs the name on the disk, as Git has it.
        ManifestFile = new DirectoryInfo(_project).EnumerateFiles(name, new EnumerationOptions { AttributesToSkip = FileAttributes.None })
            .OrderByDescending(file => file.Name == name).FirstOrDefault()?.FullName ?? path;
    }

    internal string ManifestFile { get; }

    /// <summary>The project.json of the project, relative to the repository and escaped.</summary>
    internal string Manifest => CheckPath(ManifestFile);

    internal SourceLocation Locate(AnalyzerFinding finding)
    {
        // 1.208 reports the project directory for some project rules and
        // "project.json" for others. A workflow path may include subfolders.
        // A backslash can also be a part of a name on Linux and macOS.
        string relative = Path.Exists(Path.GetFullPath(finding.FilePath, _project)) ? finding.FilePath : finding.FilePath.Replace('\\', '/');
        if (relative.Contains(':') && !Path.IsPathFullyQualified(relative))
            throw new InvalidDataException("The analyzer and source checkout use different paths.");
        string file = string.IsNullOrEmpty(relative) ? _project : Path.GetFullPath(relative, _project);
        relative = Path.GetRelativePath(_project, Path.TrimEndingDirectorySeparator(file));
        EnsureInside(relative);
        file = relative == "." || IsManifest(relative) ? ManifestFile : Path.Combine(_project, relative);
        string uri = CheckPath(file);

        if (file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) &&
            (!string.IsNullOrEmpty(finding.IdRef) || !string.IsNullOrEmpty(finding.DisplayName)))
        {
            if (!_files.TryGetValue(file, out var index))
                _files[file] = index = new ActivityIndex(file, uri);
            if (index.Resolve(finding) is { } location)
                return location;
        }

        // Code scanning uses a region for source annotations. Keep unresolved
        // results on the actual file and identify the compatibility anchor.
        return new(uri, 1, 1, 1, "file", finding.IdRef);
    }

    private string CheckPath(string file)
    {
        var relative = Path.GetRelativePath(_repository, file);
        EnsureInside(relative);
        var parts = relative.Split(Path.DirectorySeparatorChar);
        var target = _repository;
        foreach (var part in parts)
        {
            if (part.Equals(".git", StringComparison.OrdinalIgnoreCase) || part.Contains(':') || part.Any(char.IsControl))
                throw new InvalidDataException("Invalid analyzer source path.");
            target = Path.Combine(target, part);
            SourceFile.RequireOrdinaryPath(target);
        }
        if (!File.Exists(file)) throw new InvalidDataException("Expected a source file in the project.");
        return string.Join('/', parts.Select(Uri.EscapeDataString));
    }

    private static bool IsManifest(string path) => path.Equals("project.json", StringComparison.OrdinalIgnoreCase);

    private static void EnsureInside(string path)
    {
        if (Path.IsPathRooted(path) || path == ".." || path.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Expected a path inside the selected project and repository.");
    }

    private sealed class ActivityIndex
    {
        private readonly Dictionary<string, SourceLocation?> _ids = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SourceLocation?> _names = new(StringComparer.Ordinal);

        internal ActivityIndex(string file, string uri)
        {
            try
            {
                foreach (var (activity, displayName, column, end, _) in XamlWorkflow.SourceLocations(file, SourceFile.Read(file).Text))
                {
                    var location = new SourceLocation(uri, activity.Line, column, end, "activity", activity.IdRef);
                    Add(_ids, location.IdRef, location);
                    Add(_names, displayName, location);
                }
            }
            catch (Exception ex) when (ex is XmlException or InvalidDataException or System.Text.DecoderFallbackException)
            {
                // Invalid XAML may be the very reason for the analyzer finding.
                _ids.Clear();
                _names.Clear();
            }
        }

        internal SourceLocation? Resolve(AnalyzerFinding finding)
        {
            if (!string.IsNullOrEmpty(finding.IdRef)) return _ids.GetValueOrDefault(finding.IdRef);
            return string.IsNullOrEmpty(finding.DisplayName) ? null : _names.GetValueOrDefault(finding.DisplayName);
        }

        private static void Add(Dictionary<string, SourceLocation?> index, string? key, SourceLocation location)
        {
            if (!string.IsNullOrEmpty(key) && !index.TryAdd(key, location)) index[key] = null;
        }
    }
}

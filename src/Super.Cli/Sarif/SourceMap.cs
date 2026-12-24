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
        _project = Path.TrimEndingDirectorySeparator(Directory.Exists(path) ? path :
            Path.GetFileName(path).Equals("project.json", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(path)!
                : throw new InvalidDataException("Expected a project folder or project.json."));
        _repository = repository == null ? _project : Path.GetFullPath(repository);
        SourceFile.RequireOrdinaryPath(_repository);
        CheckPath(Path.Combine(_project, "project.json"));
    }

    /// <summary>The project.json of the project, relative to the repository and escaped.</summary>
    internal string Manifest => CheckPath(Path.Combine(_project, "project.json"));

    internal SourceLocation Locate(AnalyzerFinding finding)
    {
        // 1.208 reports the project directory for some project rules and
        // "project.json" for others. A workflow path may include subfolders.
        string relative = finding.FilePath.Replace('\\', '/');
        if (relative.Contains(':') && !Path.IsPathFullyQualified(relative))
            throw new InvalidDataException("The analyzer and source checkout use different paths.");
        string file = string.IsNullOrEmpty(relative) ? _project : Path.GetFullPath(relative, _project);
        file = Path.TrimEndingDirectorySeparator(file);
        if (Path.GetRelativePath(_project, file) == ".") file = Path.Combine(_project, "project.json");
        else EnsureInside(Path.GetRelativePath(_project, file));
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
                foreach (var (activity, displayName, column, end) in XamlWorkflow.SourceLocations(file, SourceFile.Read(file).Text))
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

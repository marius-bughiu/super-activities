using System.IO.Compression;
using Super.Cli.Sbom;

namespace Super.Cli.Scan;

/// <summary>The files of one project, wherever they are. Nothing is written and no link is followed.</summary>
internal abstract class ProcessFiles : IDisposable
{
    internal const string Manifest = "project.json";
    protected const int MaxFiles = 20_000;

    /// <summary>Paths relative to project.json with slashes, in a fixed order. Files of a project below this one are left out.</summary>
    internal SortedSet<string> Paths { get; } = new(StringComparer.Ordinal);
    /// <summary>Folders and files that could not be listed.</summary>
    internal List<Problem> Problems { get; } = [];

    /// <summary>The content of a file, or null for a file over the limit.</summary>
    internal abstract Task<byte[]?> ReadAsync(string path, int limit, CancellationToken token);

    public virtual void Dispose() { }

    // The folders that super verify leaves out, except .settings.
    internal static bool IsSkipped(string folder) => folder is ".git" or ".local" or ".nuget" or "node_modules" or "bin" or "obj";

    /// <summary>A Git tree and an archive can have names that lead somewhere else on a disk.</summary>
    internal static bool IsOrdinary(string path) => path.Split('/').All(part => part.Length > 0 && part.TrimEnd(' ', '.').Length == part.Length
        && !part.Equals(".git", StringComparison.OrdinalIgnoreCase) && !part.AsSpan().ContainsAny(":\\*?\"<>|") && !part.Any(char.IsControl));

    protected bool Add(string path)
    {
        if (Paths.Count < MaxFiles) return Paths.Add(path);
        if (Problems.All(problem => problem.Subject.Length > 0)) Problems.Add(new("", $"The project has more than {MaxFiles} files. The rest was not read."));
        return false;
    }
}

internal sealed class FolderFiles : ProcessFiles
{
    private readonly string _folder;

    // others: The full paths of all projects of the input. One below this folder has a report of its own.
    internal FolderFiles(string folder, IReadOnlySet<string> others, CancellationToken token)
    {
        _folder = folder;
        // Windows and macOS find the file under any case.
        if (!IsLink(Path.Combine(folder, Manifest))) Add(Manifest);
        else Problems.Add(new(Manifest, "The file is a link. It was not read."));
        var folders = new Stack<string>([folder]);
        while (folders.TryPop(out string? current) && Paths.Count < MaxFiles)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.Ordinal))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is FileInfo)
                    {
                        if (!Relative(entry.FullName).Equals(Manifest, StringComparison.OrdinalIgnoreCase)) Add(Relative(entry.FullName));
                    }
                    else if (!IsSkipped(entry.Name) && !others.Contains(entry.FullName)) folders.Push(entry.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problems.Add(new(Relative(current), "The folder cannot be read.")); }
        }

        static bool IsLink(string file)
        {
            try { return (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // Reading it tells what is wrong.
        }

        string Relative(string path) => Path.GetRelativePath(folder, path).Replace('\\', '/');
    }

    internal override Task<byte[]?> ReadAsync(string path, int limit, CancellationToken token) => ReadFileAsync(Path.Combine(_folder, path), limit, token);

    internal static async Task<byte[]?> ReadFileAsync(string file, int limit, CancellationToken token)
    {
        // A link can lead out of the scanned folder.
        SourceFile.RequireOrdinaryPath(file);
        // Excel keeps an open workbook locked for writing.
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > limit) return null;
        var content = new byte[stream.Length];
        await stream.ReadExactlyAsync(content, token);
        return content;
    }
}

/// <summary>The files of a commit. They come from the objects of Git, so there is no checkout and no filter.</summary>
internal sealed class CommitFiles : ProcessFiles
{
    private readonly GitRepository.Objects _objects;
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);

    // files: The files below the project, relative to it
    internal CommitFiles(string repository, IEnumerable<(string Path, string Id)> files)
    {
        _objects = new(repository);
        foreach (var (path, id) in files.OrderByDescending(file => file.Path == Manifest))
            if (Add(path)) _ids[path] = id;
    }

    internal override Task<byte[]?> ReadAsync(string path, int limit, CancellationToken token) => _objects.ReadAsync(_ids[path], limit, token);

    public override void Dispose() => _objects.Dispose();
}

/// <summary>The files next to project.json in a package.</summary>
internal sealed class ArchiveFiles : ProcessFiles
{
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);

    internal ArchiveFiles(string file, string folder)
    {
        _archive = ZipFile.OpenRead(file);
        foreach (var entry in _archive.Entries.OrderByDescending(entry => PackageArchive.EntryPath(entry).Equals(folder + Manifest, StringComparison.OrdinalIgnoreCase)))
        {
            string path = PackageArchive.EntryPath(entry);
            if (path.EndsWith('/') || !path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
            path = path[folder.Length..];
            if (path.Equals(Manifest, StringComparison.OrdinalIgnoreCase)) path = Manifest;
            // A second entry with the same name would hide from the report which one counts.
            if (!IsOrdinary(path) || _entries.ContainsKey(path)) Problems.Add(new("", "The package has a file with an invalid or repeated name. It was not read."));
            else if (Add(path)) _entries[path] = entry;
        }
    }

    internal override Task<byte[]?> ReadAsync(string path, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var entry = _entries[path];
        return Task.FromResult(entry.Length > limit ? null : PackageArchive.Bytes(entry, limit));
    }

    public override void Dispose() => _archive.Dispose();
}

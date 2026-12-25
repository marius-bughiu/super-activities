using System.IO.Compression;
using Super.Cli.Sbom;

namespace Super.Cli.Scan;

/// <summary>The files of one project, wherever they are. Nothing is written and no link is followed.</summary>
internal abstract class ProcessFiles(int limit = ProcessFiles.MaxFiles) : IDisposable
{
    internal const string Manifest = "project.json";
    protected const int MaxFiles = 20_000;

    /// <summary>Paths relative to project.json with slashes, in a fixed order. Files of a project below this one are left out.</summary>
    internal SortedSet<string> Paths { get; } = new(StringComparer.Ordinal);
    /// <summary>Folders and files that could not be listed.</summary>
    internal List<Problem> Problems { get; } = [];
    /// <summary>Links, closed folders and other entries that were found and are not in <see cref="Paths"/>.</summary>
    protected HashSet<string> Unread { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Whether a file was left out because of the limit.</summary>
    protected bool IsCut { get; private set; }

    /// <summary>Whether this file or folder can have something that is not in <see cref="Paths"/>. Then nobody may say that it does not exist.</summary>
    internal bool MayHide(string path) => IsCut || Unread.Any(entry => entry == "." || Contains(entry, path) || Contains(path, entry));

    private static bool Contains(string folder, string path) => (path + "/").StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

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
        if (Paths.Count < limit) return Paths.Add(path);
        if (!IsCut) Problems.Add(new("", $"The project has more than {limit} files. The rest was not read."));
        IsCut = true;
        return false;
    }
}

internal sealed class FolderFiles : ProcessFiles
{
    private readonly string _folder;

    // others: The full paths of all projects of the input. One below this folder has a report of its own.
    internal FolderFiles(string folder, IReadOnlySet<string> others, CancellationToken token, int limit = MaxFiles) : base(limit)
    {
        _folder = folder;
        // Windows and macOS find the file under any case.
        if (!IsLink(Path.Combine(folder, Manifest))) Add(Manifest);
        else Problems.Add(new(Manifest, "The file is a link. It was not read."));
        var folders = new Stack<string>([folder]);
        while (!IsCut && folders.TryPop(out string? current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.Ordinal))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) Unread.Add(Relative(entry.FullName));
                    else if (entry is FileInfo)
                    {
                        if (!Relative(entry.FullName).Equals(Manifest, StringComparison.OrdinalIgnoreCase)) Add(Relative(entry.FullName));
                    }
                    else if (!IsSkipped(entry.Name) && !others.Contains(entry.FullName)) folders.Push(entry.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Unread.Add(Relative(current));
                Problems.Add(new(Relative(current), "The folder cannot be read."));
            }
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

    // files: What is below the project, relative to it. A link, a submodule or a file with an invalid name has no ID.
    internal CommitFiles(string repository, IEnumerable<(string Path, string? Id)> files)
    {
        _objects = new(repository);
        foreach (var (path, id) in files.OrderByDescending(file => file.Path == Manifest))
            if (id != null && Add(path)) _ids[path] = id;
            else Unread.Add(path);
        if (!Paths.Contains(Manifest)) Problems.Add(new(Manifest, "The file is a link. It was not read."));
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
            if (!IsOrdinary(path) || _entries.ContainsKey(path))
            {
                Unread.Add(path);
                Problems.Add(new("", "The package has a file with an invalid or repeated name. It was not read."));
            }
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

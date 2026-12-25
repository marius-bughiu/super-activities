using System.ComponentModel;
using Super.Shared;

namespace Super.Cli.Review;

/// <summary>One version of the files: a file, a folder or a folder in a commit.</summary>
internal sealed class ReviewSource : IDisposable
{
    internal const string Unreadable = "The file cannot be opened. Check its permissions and whether another program locks it.";
    private const int MaxFiles = 20_000;
    private readonly string? _folder;
    private readonly GitRepository.Objects? _objects;

    private ReviewSource(string label, string? folder, GitRepository.Objects? objects) => (Label, _folder, _objects) = (label, folder, objects);

    internal string Label { get; }
    /// <summary>The relative path with slashes, and the ID that Git gives to the content.</summary>
    internal SortedDictionary<string, string?> Files { get; } = new(StringComparer.Ordinal);
    /// <summary>Set if the source is a single file.</summary>
    internal bool IsFile { get; private set; }

    /// <summary>
    /// Opens both versions. An existing path is a file or a folder. Anything else is a version in Git, optionally
    /// with a path behind a colon, as in main:Orders.
    /// </summary>
    // commits: Both are versions in Git, whatever files exist. The author of a checked out branch chooses its file names.
    internal static async Task<(ReviewSource Before, ReviewSource After)> OpenAsync(string before, string after, string? repository, bool commits, CancellationToken token)
    {
        var first = await OneAsync(before, after, repository, commits, token);
        try
        {
            var second = await OneAsync(after, before, repository, commits, token);
            if (first.IsFile == second.IsFile || first.Files.Count == 0 || second.Files.Count == 0) return (first, second);
            second.Dispose();
            throw new InvalidDataException("Compare two files or two folders.");
        }
        catch
        {
            first.Dispose();
            throw;
        }
    }

    /// <summary>Opens an existing file or folder, or returns null.</summary>
    internal static ReviewSource? Local(string operand, CancellationToken token)
    {
        if (File.Exists(operand))
        {
            string file = Path.GetFullPath(operand);
            if (Kind(Path.GetFileName(file)) is null) throw new InvalidDataException("Expected a XAML file or project.json.");
            RefuseLinks(file);
            var single = new ReviewSource(operand, Path.GetDirectoryName(file), null) { IsFile = true };
            single.Files[Path.GetFileName(file)] = null;
            return single;
        }
        if (Directory.Exists(operand))
        {
            var folder = new ReviewSource(operand, Path.GetFullPath(operand), null);
            RefuseLinks(folder._folder!);
            folder.AddFolder(token);
            return folder;
        }
        return null;
    }

    // The author of a branch can let a link lead to any file of the computer. Folders and commits leave links out. The folders above
    // the project belong to the user, and one of them can be a link, such as /tmp on macOS.
    private static void RefuseLinks(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        var parts = new List<string> { path };
        int inside = 1;
        for (string? folder = Path.GetDirectoryName(path); folder != null; folder = Path.GetDirectoryName(folder))
        {
            parts.Add(folder);
            // A link can lead into another project, so the outermost one counts.
            if (folder.Equals(Environment.CurrentDirectory, StringComparison.OrdinalIgnoreCase) || Path.Exists(Path.Combine(folder, ".git"))
                || HasProject(folder)) inside = parts.Count - 1;
        }
        if (parts.Take(inside).Any(part => DiskPaths.IsLink(new FileInfo(part))))
            throw new InvalidDataException("The path is a symbolic link or a junction, or leads through one. Use the path of the file or folder that it leads to.");
    }

    // Kind accepts Project.json too, which is another name on Linux. The folder can allow to open a file and not to list its names.
    private static bool HasProject(string folder) => File.Exists(Path.Combine(folder, "project.json"))
        || Directory.EnumerateFiles(folder, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.None }).Any(file => Kind(Path.GetFileName(file)) == FileKind.Project);

    private static async Task<ReviewSource> OneAsync(string operand, string other, string? repository, bool commits, CancellationToken token)
    {
        int colon = operand.IndexOf(':');
        string revision = colon < 0 ? operand : operand[..colon];
        string? partner = commits ? null : Directory.Exists(other) ? Path.GetFullPath(other) : File.Exists(other) ? Path.GetDirectoryName(Path.GetFullPath(other)) : null;
        string place = repository ?? partner ?? Environment.CurrentDirectory;
        if (!commits && (File.Exists(operand) || Directory.Exists(operand)))
        {
            // Git refuses such a name too. No version in Git starts with a dot or with the root of a drive.
            if (operand[0] != '.' && !Path.IsPathRooted(operand) && await IsVersionAsync(place, revision, token))
                throw new InvalidDataException("A version is a file or folder and also a name in Git. Write ./ in front of the path, or use --commits.");
            return Local(operand, token)!;
        }
        string? path = colon < 0 ? null : Slashes(operand[(colon + 1)..]).Trim('/');
        // A commit next to a folder means the same folder in that commit. With --repository the folder can be anywhere.
        bool derived = path == null && partner != null && repository == null;
        if (derived) path = (await GitRepository.PrefixAsync(partner!, token) + (File.Exists(other) ? Path.GetFileName(other) : "")).TrimEnd('/');
        string tree = await GitRepository.TreeAsync(place, revision, token);
        var result = new ReviewSource(operand, null, new GitRepository.Objects(place));
        bool found = string.IsNullOrEmpty(path);
        foreach (var (file, exact, id) in await GitRepository.FilesAsync(place, tree, token))
        {
            if (file == path)
            {
                if (Kind(file) is null) throw new InvalidDataException("Expected a XAML file or project.json.");
                (result.IsFile, found) = (true, true);
                result.Add(file[(file.LastIndexOf('/') + 1)..], id, exact);
                continue;
            }
            if (!string.IsNullOrEmpty(path) && !file.StartsWith(path + "/", StringComparison.Ordinal)) continue;
            found = true;
            result.Add(string.IsNullOrEmpty(path) ? file : file[(path.Length + 1)..], id, exact);
        }
        return found || derived ? result : throw new InvalidDataException("The path does not exist in one of the versions.");
    }

    private static async Task<bool> IsVersionAsync(string place, string revision, CancellationToken token)
    {
        try
        {
            await GitRepository.TreeAsync(place, revision, token);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or Win32Exception) { return false; } // Two folders need no Git.
    }

    private void AddFolder(CancellationToken token)
    {
        var folders = new Stack<string>([_folder!]);
        while (folders.TryPop(out string? folder))
        {
            token.ThrowIfCancellationRequested();
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (DiskPaths.IsLink(entry)) continue;
                if (entry is not DirectoryInfo) Add(DiskPaths.Relative(_folder!, entry.FullName), null);
                else if (!IsSkipped(entry.Name)) folders.Push(entry.FullName);
            }
        }
    }

    // Only Windows separates folders with a backslash. On other systems a file can have the name "bin\Main.xaml".
    private static string Slashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');

    // exact: Whether the path has all bytes of the name. A file that takes the place of another one would hide its changes.
    private void Add(string path, string? id, bool exact = true)
    {
        if (Kind(path) is null || path.Split('/').SkipLast(1).Any(IsSkipped)) return;
        if (Files.Count == MaxFiles) throw new InvalidDataException("More than 20,000 workflow files. Choose a smaller folder.");
        if (!exact || !Files.TryAdd(path, id)) throw new InvalidDataException("The name of a workflow file is not valid UTF-8 or occurs twice, so a change could stay hidden. Rename the file.");
    }

    // The same folders that super verify leaves out.
    private static bool IsSkipped(string folder) => folder is ".git" or ".local" or ".settings" or ".nuget" or "node_modules" or "bin" or "obj";

    internal static FileKind? Kind(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        if (path.StartsWith(".objects/", StringComparison.Ordinal) || path.Contains("/.objects/", StringComparison.Ordinal))
            return name is ".metadata" or ".content" ? FileKind.ObjectRepository : null;
        return name.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ? FileKind.Workflow
            : name.Equals("project.json", StringComparison.OrdinalIgnoreCase) ? FileKind.Project : null;
    }

    /// <summary>The content of a file, or null for a file over the size limit.</summary>
    internal async Task<byte[]?> ReadAsync(string path, CancellationToken token)
    {
        if (_objects != null) return await _objects.ReadAsync(Files[path]!, SourceFile.MaxBytes, token);
        string full = Path.Combine(_folder!, path);
        try { return new FileInfo(full).Length > SourceFile.MaxBytes ? null : await File.ReadAllBytesAsync(full, token); }
        // The original message contains the path. The caller goes on with the other files.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new InvalidDataException(Unreadable); }
    }

    public void Dispose() => _objects?.Dispose();
}

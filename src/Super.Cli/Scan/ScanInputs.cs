using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NuGet.Versioning;
using Super.Cli.Dependencies;
using Super.Cli.Sbom;
using Super.Extensions;

namespace Super.Cli.Scan;

/// <summary>Finds the projects and packages behind the inputs and scans them, a few at a time. The report has them in a fixed order.</summary>
// workspace: A private folder that the caller deletes. Clones and downloads go there.
internal sealed partial class ScanInputs(string workspace, AnalysisSource analysis)
{
    private const int MaxProcesses = 10_000;
    private const int MaxArchives = 5000;
    private readonly HashSet<string> _labels = new(StringComparer.OrdinalIgnoreCase), _ids = new(StringComparer.Ordinal);
    private readonly List<ProcessReport> _processes = [];
    private readonly List<Problem> _problems = [];
    private int _otherProjects, _otherPackages, _folders;

    internal ScanReport Report(CancellationToken token) => new(_processes, _otherProjects, _otherPackages, [.. _problems, .. analysis.Unused(token)]);

    internal async Task AddFolderAsync(string folder, CancellationToken token)
    {
        SourceFile.RequireOrdinaryPath(folder);
        string label = Label(folder);
        var projects = UiProject.Find(folder, unreadable: closed => _problems.Add(new(ScanText.Path(Id(label, folder, closed)), "The folder cannot be read.")));
        if (projects.Count == 0) _problems.Add(new(ScanText.Clean(label), "The folder has no project.json."));
        var own = new List<string>();
        foreach (string project in projects)
            if (await IsOwnAsync(limit => FolderFiles.ReadFileAsync(Path.Combine(project, ProcessFiles.Manifest), limit, token))) own.Add(project);
        var others = own.ToHashSet(StringComparer.Ordinal);
        await ScanAsync(own, project => Id(label, folder, project), async (project, id, token) =>
        {
            using var files = new FolderFiles(project, others, token);
            return await ProjectAsync(id, files, token);
        }, token);
    }

    /// <summary>Reads the current commit of a local repository, or of a copy of a remote one.</summary>
    // line: Names an entry of the list that is no repository. The entry itself can hold a password in any place.
    internal async Task AddRepositoryAsync(string repository, int line, CancellationToken token)
    {
        string label = $"line {line} of the list", clone = Path.Combine(workspace, $"repository-{_folders++}");
        try
        {
            if (IsAddress(repository))
            {
                label = Label(RemotePath(repository));
                await GitRepository.CloneAsync(repository, repository = clone, token);
            }
            else
            {
                if (!Directory.Exists(repository)) throw new InvalidDataException("The folder does not exist.");
                label = Label(repository);
                SourceFile.RequireOrdinaryPath(repository);
                if (!Path.Exists(Path.Combine(repository, ".git")) || await GitRepository.PrefixAsync(repository, token) != "")
                    throw new InvalidDataException("The folder is not the root of a Git repository.");
            }
            await CommitAsync(label, repository, token);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Only the first type has a text of this tool.
            _problems.Add(new(ScanText.Clean(label), ex is InvalidDataException ? ex.Message : "The repository cannot be read."));
        }
        // A copy that is still there goes with the workspace, or the command names it.
        finally { Delete(clone); }
    }

    private async Task CommitAsync(string label, string repository, CancellationToken token)
    {
        var listed = await GitRepository.EntriesAsync(repository, await GitRepository.TreeAsync(repository, "HEAD", token), token);
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        int invalid = listed.Count(entry => entry.Kind == EntryKind.File && !(entry.Exact && ProcessFiles.IsOrdinary(entry.Path) && ids.TryAdd(entry.Path, entry.Id)));
        if (invalid > 0)
            _problems.Add(new(ScanText.Clean(label), $"{invalid} files have a name that is not valid on every system. They were not read."));

        static string Parent(string path) => path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : "";
        // A link counts too. Its project gets a row that says so.
        var projects = listed.Where(entry => ids.ContainsKey(entry.Path) || entry.Kind == EntryKind.Link).Select(entry => entry.Path)
            .Where(path => path == ProcessFiles.Manifest || path.EndsWith("/" + ProcessFiles.Manifest, StringComparison.Ordinal))
            .Select(Parent).Distinct().Where(folder => !folder.Split('/').Any(part => ProcessFiles.IsSkipped(part) || part == ".settings"))
            .Order(StringComparer.Ordinal).ToDictionary(folder => folder, _ => new List<(string, string?)>(), StringComparer.Ordinal);
        if (projects.Count == 0) _problems.Add(new(ScanText.Clean(label), "The repository has no project.json."));
        using (var objects = new GitRepository.Objects(repository))
            foreach (string folder in projects.Keys.ToArray())
                if (ids.TryGetValue(folder.Length == 0 ? ProcessFiles.Manifest : $"{folder}/{ProcessFiles.Manifest}", out string? manifest)
                    && !await IsOwnAsync(limit => objects.ReadAsync(manifest, limit, token)))
                    projects.Remove(folder);
        foreach (var (path, _, _, id) in listed)
        {
            // A file belongs to the nearest project above it.
            string folder = Parent(path);
            bool skipped = folder.Split('/').Any(ProcessFiles.IsSkipped);
            while (folder.Length > 0 && !projects.ContainsKey(folder)) folder = Parent(folder);
            if (!skipped && projects.TryGetValue(folder, out var own)) own.Add((folder.Length == 0 ? path : path[(folder.Length + 1)..], ids.GetValueOrDefault(path) == id ? id : null));
        }
        await ScanAsync(projects.ToArray(), project => project.Key.Length == 0 ? label : $"{label}/{project.Key}", async (project, id, token) =>
        {
            using var source = new CommitFiles(repository, project.Value);
            return await ProjectAsync(id, source, token);
        }, token);
    }

    internal Task AddPackageAsync(string file, CancellationToken token)
    {
        string label = Label(file);
        return ScanAsync([file], _ => label, (_, id, token) => PackageAsync(id, file, null, token), token);
    }

    internal async Task AddPackagesAsync(string folder, CancellationToken token)
    {
        string label = Label(folder);
        var files = Files(folder, ".nupkg", closed => _problems.Add(new(ScanText.Path(Id(label, folder, closed)), "The folder cannot be read.")), token).Take(MaxArchives + 1).ToArray();
        if (files.Length == 0) _problems.Add(new(ScanText.Clean(label), "The folder has no packages."));
        if (files.Length > MaxArchives) _problems.Add(new(ScanText.Clean(label), $"The folder has more than {MaxArchives} packages. The rest was not read."));
        await ScanAsync(files.Take(MaxArchives).Order(StringComparer.Ordinal).ToArray(), file => Id(label, folder, file), (file, id, token) => PackageAsync(id, file, null, token), token);
    }

    /// <summary>The files with this extension in a folder and below it, without links.</summary>
    // unreadable: Gets each folder that cannot be read
    internal static IEnumerable<string> Files(string folder, string extension, Action<string> unreadable, CancellationToken token)
    {
        var folders = new Stack<string>([folder]);
        while (folders.TryPop(out string? current))
        {
            token.ThrowIfCancellationRequested();
            FileSystemInfo[] entries = [];
            try { entries = [.. new DirectoryInfo(current).EnumerateFileSystemInfos().OrderByDescending(entry => entry.Name, StringComparer.Ordinal)]; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable(current); }
            foreach (var entry in entries)
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                else if (entry is DirectoryInfo) folders.Push(entry.FullName);
                else if (entry.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) yield return entry.FullName;
        }
    }

    /// <summary>Downloads the newest version of each package, reads it and deletes it again.</summary>
    internal async Task AddFeedAsync(string name, NuGetFeed feed, CancellationToken token)
    {
        string label = Label(name);
        var (packages, more) = await feed.ListAsync(token, MaxArchives);
        if (packages.Count == 0) _problems.Add(new(ScanText.Clean(label), "The feed has no packages."));
        if (more) _problems.Add(new(ScanText.Clean(label), $"The feed has more packages than the {packages.Count} that it listed. The rest was not read."));
        string folder = Directory.CreateDirectory(Path.Combine(workspace, $"feed-{_folders++}")).FullName;
        await ScanAsync(packages, package => $"{label}/{package.Id}.{package.Version}.nupkg", async (package, id, token) =>
        {
            string file = Path.Combine(folder, $"{package.Id}.{package.Version}.nupkg");
            try
            {
                await feed.DownloadAsync(package.Id, package.Version, file, token);
                return await PackageAsync(id, file, package, token);
            }
            catch (UnavailableException ex) { return Broken(id, true, ex.Message); }
            finally { File.Delete(file); }
        }, token);
    }

    // name: The input and the path in it
    // scan: Gets the ID for the report
    private async Task ScanAsync<T>(IReadOnlyList<T> items, Func<T, string> name, Func<T, string, CancellationToken, Task<ProcessReport?>> scan, CancellationToken token)
    {
        int count = Math.Min(items.Count, Math.Max(0, MaxProcesses - _processes.Count));
        if (count < items.Count) _problems.Add(new("", $"The scan has more than {MaxProcesses} processes. The rest was not read."));
        var results = new ProcessReport?[count];
        string[] ids = items.Take(count).Select(item => Unique(_ids, ScanText.Path(name(item)))).ToArray();
        await Parallel.ForEachAsync(Enumerable.Range(0, count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4), CancellationToken = token },
            async (i, token) => results[i] = await scan(items[i], ids[i], token));
        _processes.AddRange(results.OfType<ProcessReport>());
    }

    /// <summary>False for a project.json of another tool. Its folder then belongs to the project above it.</summary>
    // read: Returns the content of project.json, or null above the limit
    private async Task<bool> IsOwnAsync(Func<int, Task<byte[]?>> read)
    {
        try
        {
            if (await read(SourceFile.MaxBytes) is not { } bytes || ProjectFacts.IsUiPath(SourceFile.Decode(ProcessFiles.Manifest, bytes).Text)) return true;
            _otherProjects++;
            return false;
        }
        // It can be a damaged project, so it gets a row.
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or DecoderFallbackException) { return true; }
    }

    private async Task<ProcessReport?> ProjectAsync(string id, ProcessFiles files, CancellationToken token)
    {
        var report = new ProcessReport(id, IsPackage: false);
        await ProcessScanner.RunAsync(report, files, null, legacyLayout: false, token);
        await analysis.AddAsync(report, files, token);
        return report;
    }

    // Returns null for a package without a project.
    private async Task<ProcessReport?> PackageAsync(string id, string file, (string Id, string Version)? listed, CancellationToken token)
    {
        (string? Manifest, PackageTargets? Targets, string? Id, string? Version) package;
        try
        {
            package = PackageArchive.Inspect(file, hash: false, (archive, metadata, _) =>
            {
                string? Text(string name) => metadata.Element(metadata.Name.Namespace + name)?.Value.Trim();
                // Windows - Legacy packages have the project in lib/net45.
                string? manifest = new[] { "content/", "", "lib/net45/" }.FirstOrDefault(folder => archive.Entries.Any(entry =>
                    PackageArchive.EntryPath(entry).Equals(folder + ProcessFiles.Manifest, StringComparison.OrdinalIgnoreCase)));
                PackageTargets? targets = null;
                try { if (manifest != null) targets = PackageArchive.Targets(archive, metadata); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException) { } // The project still says something.
                return (manifest, targets, Text("id"), Text("version"));
            });
        }
        catch (InvalidDataException) { return Broken(id, true, "The archive cannot be read."); }
        if (listed is { } expected && !(expected.Id.Equals(package.Id, StringComparison.OrdinalIgnoreCase)
            && NuGetVersion.TryParse(package.Version, out var number) && number == NuGetVersion.Parse(expected.Version)))
            return Broken(id, true, "The feed returned another package or version.");
        if (package.Manifest == null)
        {
            Interlocked.Increment(ref _otherPackages);
            return null;
        }
        var report = new ProcessReport(id, IsPackage: true);
        ArchiveFiles files;
        try { files = new(file, package.Manifest); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return Broken(id, true, "The archive cannot be read."); }
        using var opened = files;
        await ProcessScanner.RunAsync(report, files, package.Targets, legacyLayout: package.Manifest.StartsWith("lib/", StringComparison.Ordinal), token);
        report.Version = Fact.Of(package.Version);
        await analysis.AddAsync(report, files, token);
        return report;
    }

    private static ProcessReport Broken(string id, bool package, string reason) => new(id, package) { Problems = { new("", reason) } };

    /// <summary>The name of an input in the report, without the folders above it. Two inputs with one name get a number.</summary>
    private string Label(string path)
    {
        string name = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && name.Length > 4) name = name[..^4];
        if (name.Length == 0) name = "root";
        return Unique(_labels, ScanText.Clean(name));
    }

    // Two names can look the same in the report, because a secret in them is hidden.
    private static string Unique(HashSet<string> taken, string name)
    {
        string unique = name;
        for (int i = 2; !taken.Add(unique); i++) unique = $"{name}-{i}";
        return unique;
    }

    private static string Id(string label, string root, string path) =>
        Path.GetRelativePath(root, path) is var relative && relative == "." ? label : $"{label}/{relative.Replace('\\', '/')}";

    internal static bool IsAddress(string line) => line.Contains("://", StringComparison.Ordinal) || Ssh().IsMatch(line);

    /// <summary>The path of an address, which is the only part that a report may name.</summary>
    // An address with a password would end up in the configuration of the clone and in the list of processes.
    private static string RemotePath(string address)
    {
        if (Ssh().IsMatch(address) && !address.AsSpan().ContainsAny("?#=")) return address[(address.IndexOf(':') + 1)..];
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "ssh" or "file" && uri.Query.Length + uri.Fragment.Length == 0
            && !(uri.Scheme == "ssh" ? Uri.UnescapeDataString(uri.UserInfo).Contains(':') : uri.UserInfo.Length > 0)
            // A password with a slash ends the host too early, as in https://jane:12/34@host. A token can follow "&" instead of "?".
            && (uri.IsFile || !Uri.UnescapeDataString(uri.AbsolutePath).AsSpan().ContainsAny("@=?#"))) return uri.AbsolutePath;
        throw new InvalidDataException("Use an https or ssh address without a password or token. Git asks its own credential helper.");
    }

    // git@host:group/repository
    [GeneratedRegex(@"\A[A-Za-z0-9_][\w.-]*@[A-Za-z0-9][\w.-]*:[^\s:]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Ssh();

    /// <summary>Deletes a private folder. False if something is left of it.</summary>
    internal static bool Delete(string folder)
    {
        for (int attempt = 1; Directory.Exists(folder); attempt++)
            try
            {
                // Git writes its objects as read-only files, which Windows refuses to delete.
                if (OperatingSystem.IsWindows())
                    foreach (string file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                        File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A virus scanner or a program that is ending can hold a file for a moment.
                if (attempt == 5) return false;
                Thread.Sleep(100 * attempt);
            }
        return true;
    }
}

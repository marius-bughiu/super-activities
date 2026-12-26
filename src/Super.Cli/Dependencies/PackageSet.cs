using System.Text.Json;
using NuGet.Versioning;
using Super.Cli.Sbom;
using IOPath = System.IO.Path;

namespace Super.Cli.Dependencies;

/// <summary>One package version of the audit.</summary>
internal sealed record AuditPackage(InventoryPackage Package)
{
    internal string Id => Package.Name;
    internal string Version => Package.Version;
    internal NuGetVersion Number { get; } = NuGetVersion.Parse(Package.Version);

    /// <summary>The project itself or an archive of the scanned feed that no scanned process depends on.</summary>
    internal bool IsSubject { get; init; }

    /// <summary>The process package that the audit was started for, not one of many in a feed.</summary>
    internal bool IsTarget { get; init; }

    // Only a subject can be a process. A dependency gets every check, whatever its archive holds.
    internal bool IsProcess => IsSubject && Package.IsAutomation;

    /// <summary>Each project that names the package itself, with the version or range that it asks for.</summary>
    internal IReadOnlyList<(string Origin, string Range)> Requests { get; init; } = [];

    /// <summary>The feed that NuGet took the package from, or null if nothing recorded it.</summary>
    internal string? Feed { get; init; }

    /// <summary>From the direct dependency down to this package.</summary>
    internal IReadOnlyList<string> Path { get; init; } = [];

    /// <summary>The project.json or the archive that brings the package in.</summary>
    internal string Origin { get; init; } = "";
}

/// <summary>Something that the audit could not establish. It never counts as clean.</summary>
// Subject: A package or a data source
// Blocks: The audit is incomplete because of it
internal sealed record NotChecked(string Check, string Subject, string Reason, bool Blocks = true);

/// <summary>Where a restore takes packages from.</summary>
// Configuration: Null for a restore without the network. Only the folder is then read.
internal sealed record RestoreOptions(NuGetConfiguration? Configuration, string? Folder, string? Cache, string? Runtime);

// Collects the packages to audit. Every archive stays in the workspace until the audit is done.
internal sealed class PackageSet(string workspace, RestoreOptions source)
{
    private const int MaxArchives = 5000;
    private readonly Dictionary<(string, string, string?), int> _seen = [];
    private int _restores;

    /// <summary>A folder that is deleted after the audit.</summary>
    internal string Workspace => workspace;

    internal List<AuditPackage> Packages { get; } = [];
    internal List<NotChecked> Gaps { get; } = [];

    /// <summary>Adds a project or a process package with everything it depends on.</summary>
    /// <returns>Name and version of the project</returns>
    // The origin is where a report points to: project.json or the archive in the feed.
    internal async Task<string> AddProjectAsync(string target, string origin, CancellationToken token)
    {
        var automation = Automation.Load(target, source.Runtime);
        string folder = Directory.CreateDirectory(IOPath.Combine(workspace, $"restore-{_restores++}")).FullName;
        // Without a local feed the restore would use the network.
        if (source.Configuration == null && source.Folder == null) throw new InvalidDataException("An offline audit needs --packages.");
        // The processes of one feed share most packages. NuGet requires an empty cache for a local feed.
        string? cache = source.Configuration != null ? source.Cache ?? IOPath.Combine(workspace, "packages") : null;
        var restore = new NuGetRestore(folder, new SbomCommand(target, BomFormat.CycloneDx16, null, default,
            source.Configuration?.ForRestore(folder), source.Folder, cache, source.Runtime, false)
            { ForAudit = true }, SpdxSha1.Hash);
        var inventory = await restore.ResolveAsync(automation, token);

        if (inventory.Root.ArchiveFile != null) Add(new(inventory.Root) { IsSubject = true, IsTarget = true, Origin = origin });
        var byPurl = inventory.Packages.ToDictionary(package => package.Purl, StringComparer.Ordinal);
        var paths = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var pending = new Queue<(string Purl, string[] Path)>(inventory.Root.Dependencies.Select(purl => (purl, Array.Empty<string>())));
        while (pending.TryDequeue(out var next))
        {
            var package = byPurl[next.Purl];
            if (!paths.TryAdd(next.Purl, [.. next.Path, package.Name])) continue;
            foreach (string child in package.Dependencies) pending.Enqueue((child, paths[next.Purl]));
        }
        foreach (var package in inventory.Packages)
            Add(new(package)
            {
                Requests = automation.Packages.TryGetValue(package.Name, out string? range) ? [(origin, range)] : [], Feed = FeedOf(package),
                Path = paths.GetValueOrDefault(package.Purl) ?? [package.Name], Origin = origin
            });
        return $"{automation.Name} {automation.Version}".TrimEnd();
    }

    /// <summary>Adds every package in a folder, and the dependencies of the processes among them.</summary>
    // listed: The package that each file of a feed should be, or null for a folder of the user
    internal async Task AddFolderAsync(string folder, CancellationToken token, IReadOnlyDictionary<string, (string Id, string Version)>? listed = null)
    {
        if (!Directory.Exists(folder)) throw new InvalidDataException("The feed folder does not exist.");
        var files = Directory.EnumerateFiles(folder, "*.nupkg", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false,
            MatchCasing = MatchCasing.CaseInsensitive
        }).Take(MaxArchives + 1).Order(StringComparer.Ordinal).ToArray();
        if (files.Length > MaxArchives)
            Gaps.Add(new("feed", "feed", $"The folder has more than {MaxArchives} packages. The rest was not read."));
        if (files.Length == 0) throw new InvalidDataException("The feed has no packages.");
        foreach (string file in files.Take(MaxArchives))
        {
            token.ThrowIfCancellationRequested();
            string name = IOPath.GetRelativePath(folder, file).Replace('\\', '/');
            InventoryPackage package;
            try
            {
                package = PackageArchive.Read(file, []);
                if (!Automation.PackageId(package.Name)) throw new InvalidDataException();
                package = package with { Version = NuGetRestore.Normalize(package.Version) };
            }
            catch (InvalidDataException)
            {
                Gaps.Add(new("package", name, "The archive cannot be read."));
                continue;
            }
            if (listed?[name] is var (id, version) && !(package.Name.Equals(id, StringComparison.OrdinalIgnoreCase)
                && package.Version.Equals(NuGetRestore.Normalize(version), StringComparison.OrdinalIgnoreCase)))
            {
                Gaps.Add(new("package", $"{id} {version}", "The feed returned another package or version."));
                continue;
            }
            Add(new(package) { IsSubject = true, Origin = name });
            if (!package.IsAutomation) continue;
            // One process with a missing feed must not hide the findings of the others.
            try { await AddProjectAsync(file, name, token); }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            {
                Gaps.Add(new("dependencies", package.Name, error is InvalidDataException ? error.Message
                    : "The dependencies of this process cannot be read."));
            }
        }
    }

    /// <summary>Downloads the newest version of each package of a feed, then adds them like a folder.</summary>
    internal async Task AddFeedAsync(NuGetFeed feed, CancellationToken token)
    {
        string folder = Directory.CreateDirectory(IOPath.Combine(workspace, "feed")).FullName;
        var (packages, more) = await feed.ListAsync(token);
        if (packages.Count == 0) throw new InvalidDataException("The feed has no packages.");
        if (more) Gaps.Add(new("feed", "feed", $"The feed has more packages than the {packages.Count} that it listed. The rest was not read."));
        var listed = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var (id, version) in packages)
        {
            string name = $"{id}.{version}.nupkg", file = IOPath.Combine(folder, name);
            try
            {
                await feed.DownloadAsync(id, version, file, token);
                listed[name] = (id, version);
            }
            catch (UnavailableException error)
            {
                File.Delete(file);
                Gaps.Add(new("package", $"{id} {version}", error.Message));
            }
        }
        if (listed.Count > 0) await AddFolderAsync(folder, token, listed);
    }

    private void Add(AuditPackage package)
    {
        var key = (package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant(), package.Package.Sha256);
        if (!_seen.TryAdd(key, Packages.Count))
        {
            // The same archive can be in the feed and be a dependency of several processes there. The checks of a
            // dependency need its feed and all requests, whichever file name comes first.
            int index = _seen[key];
            var known = Packages[index];
            Packages[index] = (known.IsSubject && !package.IsSubject ? package : known) with
            {
                Feed = known.Feed ?? package.Feed, Requests = [.. known.Requests, .. package.Requests]
            };
            return;
        }
        Packages.Add(package);
        if (package.Package.Unreadable)
            Gaps.Add(new("package", $"{package.Id} {package.Version}", "The archive cannot be read."));
        foreach (var file in package.Package.Files.Where(file => (file.Capabilities & Capabilities.Unreadable) != 0))
            // The capabilities are an inventory. A file that is no assembly does not make the audit incomplete.
            Gaps.Add(new("capabilities", $"{package.Id} {package.Version}", $"{file.Path} is not a valid assembly.", Blocks: false));
    }

    // NuGet records the source next to each package that it installs. With --packages, a folder that an earlier
    // connected restore filled still has these records.
    private string? FeedOf(InventoryPackage package)
    {
        string id = package.Name.ToLowerInvariant(), version = package.Version.ToLowerInvariant();
        string archive = source.Folder == null ? package.ArchiveFile!
            : IOPath.Combine(source.Folder, id, version, $"{id}.{version}.nupkg");
        foreach (string file in NuGetRestore.SourceFiles(archive))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                return document.RootElement.GetProperty("source").GetString();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                or KeyNotFoundException or InvalidOperationException) { }
        }
        return null;
    }
}

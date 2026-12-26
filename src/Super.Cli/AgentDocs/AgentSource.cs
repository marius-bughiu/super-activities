using System.IO.Compression;
using Super.Cli.Dependencies;
using Super.Cli.Sbom;
using Super.Extensions;
using IOPath = System.IO.Path;

namespace Super.Cli.AgentDocs;

// Content: Null if the file is too large, beyond the budget or cannot be read
// Start: The first bytes of a file without content. They can show that it is a program.
// Skipped: The file is beyond the budget.
internal sealed record AgentFile(string Path, long Size, byte[]? Content, byte[]? Start = null, bool Skipped = false);

/// <summary>What one report, or one version in a comparison, can still read.</summary>
// A single package must not keep the tool busy for hours or fill the memory.
internal sealed class ReadBudget
{
    internal const long Bytes = 128L * 1024 * 1024;
    private long _used;

    internal bool Take(long size, Action<string> gap)
    {
        if ((_used += size) <= Bytes) return true;
        gap($"All files together are larger than {Bytes / 1024 / 1024} MiB. The rest was not read.");
        return false;
    }
}

/// <summary>The documentation of a package, or a folder of the project with skills, hooks or commands.</summary>
// Name: Package ID, or the folder relative to the root of the report
// Folder: Where an agent finds the files in the project
internal sealed record AgentSource(string Name, string? Version, string Folder)
{
    internal const string Studio = ".local/docs/packages/";
    internal const int MaxFiles = 10_000;
    internal const int MaxFileBytes = 4 * 1024 * 1024;
    private const int MaxDepth = 16;
    private const int StartBytes = 4096;

    internal AuditPackage? Package { get; init; }
    internal string Label => Version == null ? Name : $"{Name} {Version}";

    /// <summary>
    /// The folders of a project where uip skills install --local and the agents themselves expect skills, most of them
    /// from https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/concepts-skills. Claude Code loads its
    /// commands like skills.
    /// The local store .uipath/.skills is a cache that no agent is documented to read.
    /// </summary>
    internal static readonly (string Folder, string Agents)[] ProjectFolders =
    [
        (".agents/skills", "Codex, Antigravity, Devin, Copilot and Gemini CLI"),
        (".autopilot/hooks", "UiPath Autopilot"),
        (".autopilot/skills", "UiPath Autopilot"),
        (".claude/commands", "Claude Code"),
        (".claude/skills", "Claude Code and Copilot"),
        (".cursor/skills", "Cursor"),
        (".gemini/skills", "Gemini CLI"),
        (".github/skills", "GitHub Copilot"),
        (".kiro/skills", "Kiro"),
        (".opencode/commands", "OpenCode"),
        (".opencode/skills", "OpenCode"),
        (".windsurf/skills", "Windsurf")
    ];

    /// <summary>The files of a package that Studio copies into a project, from content/docs of the archive.</summary>
    internal static IEnumerable<AgentFile> ReadPackage(string archiveFile, Action<string> gap, ReadBudget? budget = null)
    {
        budget ??= new();
        ZipArchive archive;
        try
        {
            var stream = File.OpenRead(archiveFile);
            try { archive = new ZipArchive(stream, ZipArchiveMode.Read); }
            catch { stream.Dispose(); throw; }
        }
        catch (Exception error) when (!ExceptionGuard.IsFatal(error))
        {
            gap("The archive cannot be read.");
            yield break;
        }
        using (archive)
        {
            ZipArchiveEntry[] entries;
            try { entries = archive.Entries.Count <= PackageArchive.MaxEntries ? [.. archive.Entries] : throw new InvalidDataException(); }
            catch (InvalidDataException) { entries = []; gap("The archive cannot be read."); }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                string? path;
                try { path = DocumentPath(entry.FullName); }
                catch (InvalidDataException)
                {
                    gap("The archive has an entry with a path that leaves it or that is not valid.");
                    continue;
                }
                if (path == null) continue;
                if (!seen.Add(path)) gap("The archive has two files with the same path.");
                if (seen.Count > MaxFiles)
                {
                    gap($"The package has more than {MaxFiles} files. The rest was not read.");
                    break;
                }
                byte[]? content = null, start = null;
                bool small = entry.Length <= MaxFileBytes, fits = small && budget.Take(entry.Length, gap);
                try
                {
                    if (fits) content = PackageArchive.Bytes(entry, MaxFileBytes);
                    else using (var stream = entry.Open()) start = Beginning(stream);
                }
                catch (Exception error) when (!ExceptionGuard.IsFatal(error)) { gap("The archive has a file that cannot be unpacked."); }
                yield return new(path, entry.Length, content, start, small && !fits);
            }
        }
    }

    /// <summary>The path below content/docs, or null for any other entry.</summary>
    internal static string? DocumentPath(string entry)
    {
        // NuGet decodes the names of entries when it unpacks a package, and Windows ignores the case and dots at the end.
        string path = (entry.Contains('%') ? Uri.UnescapeDataString(entry) : entry).Replace('\\', '/');
        if (path.EndsWith('/')) return null;
        var parts = path.Split('/').Where(part => part is not ("" or ".")).ToArray();
        // NuGet unpacks no package with an absolute path either.
        if (path.StartsWith('/') || parts.Contains("..") || path.Length > 1024 || path.Contains(':') || path.Contains('\0')) throw new InvalidDataException();
        return parts.Length > 2 && Is(parts[0], "content") && Is(parts[1], "docs") ? string.Join('/', parts.Skip(2)) : null;

        static bool Is(string part, string name) => part.TrimEnd('.', ' ').Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The skills in a project and in the folders above it, up to the root of the repository.</summary>
    // Deep: False for a folder that holds skills, because each skill is a source of its own
    internal static IEnumerable<(AgentSource Source, DirectoryInfo Folder, bool Deep)> Skills(string project, string root, Action<string, string> gap)
    {
        for (var level = new DirectoryInfo(project); level != null; level = level.Parent)
        {
            string prefix = IOPath.GetRelativePath(root, level.FullName).Replace('\\', '/');
            foreach (var (name, _) in ProjectFolders)
            {
                var folder = new DirectoryInfo(IOPath.Combine(level.FullName, name));
                string path = prefix == "." ? name : $"{prefix}/{name}";
                // The parent, such as .claude, can be a link too.
                if (Link(folder.Parent!) || Link(folder)) { gap(path, "The folder is a link. It was not read."); continue; }
                // Only a skill has a folder of its own.
                bool skills = name.EndsWith("/skills", StringComparison.Ordinal);
                DirectoryInfo[] found = [];
                bool exists = false;
                try
                {
                    // Exists would also be false without the permission to look.
                    if ((File.GetAttributes(folder.FullName) & FileAttributes.Directory) == 0) continue;
                    exists = true;
                    if (skills) found = folder.GetDirectories("*", All);
                }
                catch (Exception error) when (!exists && error is (FileNotFoundException or DirectoryNotFoundException)) { continue; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { gap(path, Unreadable); }
                foreach (var skill in found.OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    if (!SourceFile.IsLink(skill)) yield return (new($"{path}/{skill.Name}", null, $"{path}/{skill.Name}"), skill, true);
                    else if (!LeadsToSkills(skill, project, root)) gap($"{path}/{skill.Name}", "The skill is a link to a folder that this command does not read.");
                }
                yield return (new(path, null, path), folder, !skills);
            }
            if (IOPath.GetRelativePath(root, level.FullName) == ".") yield break;
        }

        static bool Link(DirectoryInfo folder) => folder.Exists && SourceFile.IsLink(folder);
    }

    private const string Unreadable = "A folder cannot be read.";
    private static readonly EnumerationOptions All = new() { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false };

    // A tool can install a skill once and link it from the folders of the other agents.
    private static bool LeadsToSkills(DirectoryInfo link, string project, string root)
    {
        string? target;
        try { target = link.ResolveLinkTarget(returnFinalTarget: true)?.FullName; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        for (var level = new DirectoryInfo(project); target != null && level != null; level = level.Parent)
        {
            if (ProjectFolders.Any(folder => IOPath.GetDirectoryName(IOPath.TrimEndingDirectorySeparator(target)) == IOPath.GetFullPath(IOPath.Combine(level.FullName, folder.Folder)))) return true;
            if (IOPath.GetRelativePath(root, level.FullName) == ".") return false;
        }
        return false;
    }

    /// <summary>The files of a folder. Links are never followed.</summary>
    // deep: Whether to read the folders in it too
    internal static IEnumerable<AgentFile> ReadFolder(DirectoryInfo folder, bool deep, Action<string> gap, ReadBudget? budget = null)
    {
        budget ??= new();
        var pending = new Stack<(DirectoryInfo Folder, string Path, int Depth)>([(folder, "", 0)]);
        int count = 0;
        while (pending.TryPop(out var next))
        {
            FileSystemInfo[] items;
            try { items = next.Folder.GetFileSystemInfos("*", All); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { gap(Unreadable); continue; }
            foreach (var item in items.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                string path = next.Path + item.Name;
                if (item is DirectoryInfo && !deep) continue;
                if (SourceFile.IsLink(item)) gap("The folder has a link. It was not followed.");
                else if (item is DirectoryInfo child)
                {
                    if (next.Depth == MaxDepth) gap($"The folder has more than {MaxDepth} levels. The rest was not read.");
                    else pending.Push((child, path + "/", next.Depth + 1));
                }
                else if (++count > MaxFiles)
                {
                    gap($"The folder has more than {MaxFiles} files. The rest was not read.");
                    yield break;
                }
                else yield return Read((FileInfo)item, path, gap, budget);
            }
        }
    }

    private static byte[] Beginning(Stream stream)
    {
        byte[] bytes = new byte[StartBytes];
        return bytes[..stream.ReadAtLeast(bytes, StartBytes, throwOnEndOfStream: false)];
    }

    private static AgentFile Read(FileInfo file, string path, Action<string> gap, ReadBudget budget)
    {
        try
        {
            using var stream = file.OpenRead();
            long size = stream.Length;
            bool small = size <= MaxFileBytes;
            if (!small || !budget.Take(size, gap)) return new(path, size, null, Beginning(stream), small);
            byte[] content = new byte[size];
            stream.ReadExactly(content);
            return new(path, size, content);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            gap("The folder has a file that cannot be read.");
            return new(path, 0, null);
        }
    }
}

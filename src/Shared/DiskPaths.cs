using System.IO.Enumeration;

namespace Super.Shared;

/// <summary>Files and folders of a project. No symbolic link or junction is followed, because it can lead out of the project.</summary>
internal static class DiskPaths
{
    /// <summary>
    /// Whether a file or folder is a link or a junction. Windows marks everything that OneDrive keeps in step with the cloud
    /// in the same way, but that leads nowhere else.
    /// </summary>
    internal static bool IsLink(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null;

    /// <summary>The same for the path of a file or folder. A missing one is an error.</summary>
    internal static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 && new FileInfo(path).LinkTarget != null;

    /// <summary>The files with this pattern in any case. No link is in the result, and nothing behind one.</summary>
    internal static IEnumerable<string> Files(string folder, string pattern, bool below, bool ignoreInaccessible = false) =>
        new FileSystemEnumerable<string>(folder, static (ref FileSystemEntry entry) => entry.ToSpecifiedFullPath(),
            new() { RecurseSubdirectories = below, AttributesToSkip = 0, IgnoreInaccessible = ignoreInaccessible })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && FileSystemName.MatchesSimpleExpression(pattern, entry.FileName) && !IsLink(ref entry),
            ShouldRecursePredicate = static (ref FileSystemEntry entry) => !IsLink(ref entry)
        };

    /// <summary>The path below a folder with slashes. On Linux and macOS the name of a file can contain a backslash.</summary>
    internal static string Relative(string folder, string path) => Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');

    private static bool IsLink(ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(entry.ToFileSystemInfo());
}

using Super.Shared;
using Xunit;

namespace Super.Cli.Tests;

public sealed class DiskPathsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("super-paths-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void ListsFilesInAnyCaseWithoutFoldersAndOtherNames()
    {
        foreach (string name in new[] { "a.json", "B.JSON", ".hidden.json", "a.json.bak", "Sub/c.json", ".git/d.json" }) Write(name);
        _root.CreateSubdirectory("folder.json");
        Assert.Equal([".git/d.json", ".hidden.json", "B.JSON", "Sub/c.json", "a.json"], Files(below: true));
        Assert.Equal([".hidden.json", "B.JSON", "a.json"], Files(below: false));
    }

    [Fact]
    public void AMissingOrClosedFolderIsAnErrorUnlessTheCallerIgnoresIt()
    {
        Assert.Throws<DirectoryNotFoundException>(() => DiskPaths.Files(Path.Combine(_root.FullName, "missing"), "*", below: true).ToArray());
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        Write("a.json");
        Write("closed/b.json");
        string closed = Path.Combine(_root.FullName, "closed");
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Files(below: true));
            Assert.Equal(["a.json"], DiskPaths.Files(_root.FullName, "*.json", below: true, ignoreInaccessible: true).Select(Relative));
        }
        finally { File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void LeavesOutLinksAndWhatIsBehindThem()
    {
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        string file = Write("a.json"), folder = _root.CreateSubdirectory("Sub").FullName;
        Write("Sub/b.json");
        string alias = Path.Combine(_root.FullName, "alias.json"), linked = Path.Combine(_root.FullName, "Linked"), broken = Path.Combine(_root.FullName, "broken.json");
        File.CreateSymbolicLink(alias, file);
        File.CreateSymbolicLink(broken, "missing.json");
        Directory.CreateSymbolicLink(linked, folder);
        Assert.Equal(["Sub/b.json", "a.json"], Files(below: true));
        Assert.All([alias, broken, linked], path => Assert.True(DiskPaths.IsLink(path)));
        Assert.All([file, folder], path => Assert.False(DiskPaths.IsLink(path)));
        Assert.True(DiskPaths.IsLink(new DirectoryInfo(linked)));
        Assert.Throws<FileNotFoundException>(() => DiskPaths.IsLink(Path.Combine(_root.FullName, "missing")));
    }

    [Fact]
    public void AFileInTheCloudIsNoLink()
    {
        if (!OperatingSystem.IsWindows()) return;
        string file = Write("a.json");
        CloudFile.Mark(file);
        Assert.False(DiskPaths.IsLink(file));
        Assert.False(DiskPaths.IsLink(new FileInfo(file)));
        Assert.Equal(["a.json"], Files(below: true));
        Assert.IsNotType<InvalidDataException>(Record.Exception(() => SourceFile.Read(file)));
    }

    [Fact]
    public void OnlyWindowsSeparatesFoldersWithABackslash()
    {
        string path = Path.Combine(_root.FullName, "Sub", "a\\b.json");
        Assert.Equal(OperatingSystem.IsWindows() ? "Sub/a/b.json" : "Sub/a\\b.json", Relative(path));
        Assert.Equal(".", Relative(_root.FullName));
    }

    private string Write(string name)
    {
        string path = Path.Combine(_root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
        return path;
    }

    private string Relative(string path) => DiskPaths.Relative(_root.FullName, path);

    private string[] Files(bool below) => DiskPaths.Files(_root.FullName, "*.json", below).Select(Relative).Order(StringComparer.Ordinal).ToArray();
}

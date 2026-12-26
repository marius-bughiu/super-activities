using System.Diagnostics;
using System.Security.Cryptography;
using Super.Cli.Tests.Review;
using Xunit;

namespace Super.Cli.Tests.Scan;

public sealed class RepositoryTests : IDisposable
{
    private readonly ScanFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private string Repository(string name, Action<string> fill)
    {
        string root = Directory.CreateDirectory(Path.Combine(_fixture.Estate, name)).FullName;
        ReviewFixture.GitIn(root, "init", "--quiet", "--initial-branch", "main");
        fill(name);
        ReviewFixture.GitIn(root, "add", "--all");
        ReviewFixture.GitIn(root, "commit", "--quiet", "--allow-empty", "-m", "Projects");
        return root;
    }

    private string List(params string[] lines)
    {
        string file = Path.Combine(_fixture.Root, "list.txt");
        File.WriteAllLines(file, lines);
        return file;
    }

    // Every file with its content, its time and its attributes, .git included.
    private static string[] State(string folder) => new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Select(entry =>
        {
            entry.Refresh(); // The listing of a folder on Windows can have older times.
            return $"{entry.FullName} {entry.LastWriteTimeUtc.Ticks} {entry.Attributes} {(entry is FileInfo file ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))) : "")}";
        }).Order(StringComparer.Ordinal).ToArray();

    private static void AssertUnchanged(string folder, string[] before)
    {
        string[] after = State(folder), changed = [.. before.Except(after), .. after.Except(before)];
        Assert.True(changed.Length == 0, string.Join("\n", changed));
    }

    [Fact]
    public async Task ReadsTheCommitAndWritesNothing()
    {
        string orders = Repository("orders", name => { _fixture.Project($"{name}/Load"); _fixture.Project($"{name}/Post", ScanFixture.Manifest("Portable")); _fixture.Project($"{name}/bin/Old"); });
        // A hook, a filter or a watcher of the repository must not run. Each one would leave a file.
        string mark = Path.Combine(_fixture.Root, "ran").Replace('\\', '/');
        ReviewFixture.GitIn(orders, "config", "core.fsmonitor", $"touch '{mark}'; true");
        ReviewFixture.GitIn(orders, "config", "filter.mark.smudge", $"touch '{mark}'; cat");
        ReviewFixture.GitIn(orders, "config", "uploadpack.packObjectsHook", $"touch '{mark}'; exec");
        File.WriteAllText(Path.Combine(orders, ".git", "hooks", "post-checkout"), $"#!/bin/sh\ntouch '{mark}'\n");
        // Only the commit counts, so the report does not depend on what somebody is working on.
        File.WriteAllText(Path.Combine(orders, "Load", "project.json"), ScanFixture.Manifest("Legacy"));
        _fixture.Project("orders/Draft");

        var before = State(_fixture.Estate);
        var scan = await _fixture.ScanAsync(0, "--repos", List("# our estate", "", "estate/orders"));
        var folder = await _fixture.ScanAsync(0, _fixture.Estate);
        AssertUnchanged(_fixture.Estate, before);
        Assert.False(File.Exists(mark));
        Assert.Equal(["orders/Load", "orders/Post"], scan.Ids);
        Assert.Equal("windows", scan.Fact("orders/Load", "compatibility"));
        Assert.Equal(["estate/orders/Draft", "estate/orders/Load", "estate/orders/Post"], folder.Ids);
        Assert.Equal("windows-legacy", folder.Fact("estate/orders/Load", "compatibility"));
        Assert.Equal("main", ReviewFixture.GitIn(orders, "branch", "--format=%(refname:short)"));
    }

    [Fact]
    public async Task ClonesARemoteRepositoryIntoAFolderThatIsDeleted()
    {
        string orders = Repository("orders", name => _fixture.Project(name));
        var before = State(_fixture.Estate);
        var scan = await _fixture.ScanAsync(0, "--repos", List(new Uri(orders).AbsoluteUri));
        Assert.Equal(["orders"], scan.Ids);
        Assert.Equal("windows", scan.Fact("orders", "compatibility"));
        AssertUnchanged(_fixture.Estate, before);
        // Other tests scan at the same time, but only this class clones.
        Assert.DoesNotContain(Directory.GetDirectories(Path.GetTempPath(), "super-scan-*"), folder => Directory.Exists(Path.Combine(folder, "repository-0")));
    }

    [Fact]
    public async Task OneBrokenRepositoryCostsOnlyItsOwnEntry()
    {
        Repository("orders", name => _fixture.Project(name));
        Repository("empty", _ => { });
        Directory.CreateDirectory(Path.Combine(_fixture.Estate, "plain"));
        Directory.CreateDirectory(Path.Combine(_fixture.Estate, "new"));
        ReviewFixture.GitIn(Path.Combine(_fixture.Estate, "new"), "init", "--quiet");
        string gone = new Uri(Path.Combine(_fixture.Root, "gone.git")).AbsoluteUri;
        var scan = await _fixture.ScanAsync(3, "--repos", List("estate/plain", "estate/new", "estate/empty", gone, "ext::sh -c touch%20x", "http://contoso.invalid/x", "estate/orders"));
        Assert.Equal(["orders"], scan.Ids);
        Assert.Equal([
            "plain: The folder is not the root of a Git repository.",
            "new: Git does not know one of the versions here. Check the name, the folder and how much history was fetched.",
            "empty: The repository has no project.json.",
            "gone: Git cannot clone the repository. Check the address and sign in to the host first.",
            "line 5 of the list: The folder does not exist.",
            "line 6 of the list: Use an https or ssh address without a password or token. Git asks its own credential helper."
        ], scan.Problems);
    }

    // The index gets the links, because Windows may forbid to create one.
    [Fact]
    public async Task ALinkIsNoMissingFile()
    {
        string orders = Repository("orders", name =>
        {
            _fixture.Project($"{name}/Load");
            _fixture.Project($"{name}/Post", ScanFixture.Manifest(main: "Flows/Main.xaml"));
            _fixture.Write($"{name}/Linked/Main.xaml", ScanFixture.Workflow(""));
        });
        string target = Path.Combine(_fixture.Root, "target");
        File.WriteAllText(target, "../shared");
        string blob = ReviewFixture.GitIn(orders, "hash-object", "-w", target);
        foreach (string link in new[] { "Load/.settings", "Post/Flows", "Linked/project.json" }) ReviewFixture.GitIn(orders, "update-index", "--add", "--cacheinfo", $"120000,{blob},{link}");
        ReviewFixture.GitIn(orders, "commit", "--quiet", "-m", "Links");
        var scan = await _fixture.ScanAsync(3, "--repos", List("estate/orders"));
        Assert.Equal(["orders/Linked", "orders/Load", "orders/Post"], scan.Ids);
        Assert.Equal(["project.json: The file is a link. It was not read."], Scan.Texts(scan.Process("orders/Linked")));
        Assert.Equal(["unknown", "absent"], [scan.Fact("orders/Load", "superSettings"), scan.Fact("orders/Post", "superSettings")]);
        Assert.Equal("unknown: unreadable", scan.Fact("orders/Post", "superInitializeFirst"));
        Assert.Equal(["Flows/Main.xaml: The entry point cannot be read."], Scan.Texts(scan.Process("orders/Post")));
    }

    // As text, two names that differ in a byte outside UTF-8 look the same. A file system can refuse them, so this adds one to the index.
    [Fact]
    public async Task ReportsFilesWithoutAReadableName()
    {
        string orders = Repository("orders", name => _fixture.Project(name));
        string id = ReviewFixture.GitIn(orders, "rev-parse", "HEAD:project.json");
        File.WriteAllBytes(Path.Combine(_fixture.Root, "tree"), [.. "100644 "u8, 0x80, .. ".xaml"u8, 0, .. Convert.FromHexString(id),
            .. "100644 "u8, .. "project.json"u8, 0, .. Convert.FromHexString(id)]);
        string tree = ReviewFixture.GitIn(orders, "hash-object", "-t", "tree", "-w", "--literally", Path.Combine(_fixture.Root, "tree"));
        ReviewFixture.GitIn(orders, "update-ref", "HEAD", ReviewFixture.GitIn(orders, "commit-tree", tree, "-m", "Names"));
        var scan = await _fixture.ScanAsync(3, "--repos", List("estate/orders"));
        Assert.Equal(["orders"], scan.Ids);
        Assert.Contains("orders: 1 files have a name that is not valid on every system. They were not read.", scan.Problems);
    }

    // Windows deletes no folder that a program still uses. Kill alone returns before the program has ended.
    [Fact]
    public void AStoppedProgramHasEnded()
    {
        string root = Repository("orders", _ => { });
        for (int i = 0; i < 30; i++)
        {
            using var git = Process.Start(GitRepository.Command(root, "cat-file", "--batch"))!;
            GitRepository.Stop(git);
            Assert.True(git.HasExited);
        }
    }

    [Theory]
    [InlineData("https://contoso.com/orders.git", true)]
    [InlineData("ssh://git@contoso.com/orders.git", true)]
    [InlineData("git@contoso.com:team/orders.git", true)]
    [InlineData("../orders", false)]
    [InlineData("C:\\repositories\\orders", false)]
    [InlineData("--upload-pack=x", false)]
    public void TellsAnAddressFromAPath(string line, bool address) => Assert.Equal(address, Super.Cli.Scan.ScanInputs.IsAddress(line));

    [Fact]
    public async Task ExplainsAnEmptyList()
    {
        var (code, _, error) = await _fixture.RunAsync("--repos", List("# nothing"));
        Assert.Equal((2, "List each local Git root exactly once.\n"), (code, error));
    }
}

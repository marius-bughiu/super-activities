using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Super.Cli.Tests;

public sealed class BatchTests : IDisposable
{
    private const string Manifest = """{"main":"Main.xaml","dependencies":{}}""";
    private const string Workflow = """
        <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities">
          <Sequence>
            <WriteLine Text="Keep this" />
          </Sequence>
        </Activity>
        """;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super CLI batch ");

    [Fact]
    public void TreeReportsInOrderSkipsLibrariesAndBuildFoldersAndDoesNotCommit()
    {
        var root = Repository("tree", "Z/Last", "First");
        var library = Directory.CreateDirectory(Path.Combine(root, "Library"));
        var manifest = Path.Combine(library.FullName, "project.json");
        const string skipped = """{"designOptions":{"outputType":"Library"}}""";
        File.WriteAllText(manifest, skipped);
        foreach (var name in new[] { ".local", ".settings", "node_modules", "bin", "obj" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, name));
            File.WriteAllText(Path.Combine(folder.FullName, "project.json"), "invalid");
        }

        var result = Run(1, "verify", "--tree", root, "--json");
        using var report = JsonDocument.Parse(result.Output);
        var projects = report.RootElement.GetProperty("projects");
        Assert.Equal(3, projects.GetArrayLength());
        Assert.Equal(Path.Combine(root, "First"), projects[0].GetProperty("project").GetString());
        Assert.Equal("Library", projects[1].GetProperty("skipped").GetString());
        Assert.Equal(Path.Combine(root, "Z", "Last"), projects[2].GetProperty("project").GetString());

        var preview = Run(0, "inject", "--tree", root, "--version", "2.0.0", "--dry-run");
        Assert.Contains("+++ b/First/Main.xaml", preview.Output);
        Assert.Contains("+++ b/Z/Last/project.json", preview.Output);
        Assert.Contains("Skipped Library", preview.Error);
        AssertUnchanged(Path.Combine(root, "First"));
        AssertUnchanged(Path.Combine(root, "Z", "Last"));

        Run(0, "inject", "--tree", root, "--version", "2.0.0");
        Run(0, "verify", "--tree", root);
        Assert.Equal(skipped, File.ReadAllText(manifest));
        Assert.Empty(Run(0, "inject", "--tree", root).Output);
        Assert.Equal("main", Git(root, "branch", "--show-current"));
        Assert.Equal("1", Git(root, "rev-list", "--count", "HEAD"));
        Assert.Equal("First/Main.xaml\nFirst/project.json\nZ/Last/Main.xaml\nZ/Last/project.json",
            Git(root, "diff", "--name-only"));
    }

    [Fact]
    public void TreeRequiresProjectsAndPlansEveryEditBeforeWriting()
    {
        var root = _root.FullName;
        Run(2, "verify", "--tree", root);
        var first = Path.Combine(root, "First");
        Project(first);
        var last = _root.CreateSubdirectory("Last");
        File.WriteAllText(Path.Combine(last.FullName, "project.json"), "invalid");
        Run(2, "inject", "--tree", root, "--version", "2.0.0");
        AssertUnchanged(first);
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("2.0.0-preview.1")]
    public void LegacyAppInsightsStopsTheWholeTreeBeforePreviewOrWrite(string version) =>
        AssertTreeRejected(version, """{"main":"Main.xaml","dependencies":{"M.Super.AppInsights.Activities":"[1.0.1]"}}""",
            "M.Super.AppInsights.Activities 1.0.1");

    [Fact]
    public void WindowsLegacyStopsTheWholeTreeBeforePreviewOrWrite() =>
        AssertTreeRejected("2.0.0", """{"main":"Main.xaml","targetFramework":"Legacy"}""", "Windows-Legacy");

    private void AssertTreeRejected(string version, string manifest, string reason)
    {
        var root = _root.FullName;
        Project(Path.Combine(root, "First"), """{"main":"Main.xaml","targetFramework":"Windows"}""");
        Project(Path.Combine(root, "Last"), manifest);
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);

        string[] inject = ["inject", "--tree", root, "--version", version];
        foreach (var args in new[] { [.. inject, "--dry-run"], inject })
        {
            var result = Run(2, args);
            Assert.Empty(result.Output);
            Assert.Contains("Last", result.Error);
            Assert.Contains(reason, result.Error);
            Assert.Equal(before.Count, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public void RepositoriesPreviewThenCommitOncePerRootWithoutPushing()
    {
        var first = Repository("one repo", "A", "B [EU]");
        var second = Repository("second", ".");
        var list = List("# relative to the list file", "", "  one repo/  ", second);
        var remote = _root.CreateSubdirectory("remote.git").FullName;
        Git(remote, "init", "--bare", "--template=");
        Git(first, "remote", "add", "origin", remote);
        const string branch = "codex/onboard";
        string[] inject = ["inject", "--repos", list, "--version", "2.0.0", "--branch", branch];

        var verification = Run(1, "verify", "--repos", list, "--json");
        using var report = JsonDocument.Parse(verification.Output);
        Assert.Equal(3, report.RootElement.GetProperty("projects").GetArrayLength());
        var preview = Run(0, [.. inject, "--dry-run"]);
        Assert.Contains("+++ b/B [EU]/Main.xaml", preview.Output);
        Assert.Contains("+++ b/project.json", preview.Output);
        foreach (var repo in new[] { first, second }) AssertPristine(repo);

        Run(0, inject);
        Run(0, "verify", "--repos", list);
        Assert.Empty(Run(0, inject).Output);
        Assert.Equal("A/Main.xaml\nA/project.json\nB [EU]/Main.xaml\nB [EU]/project.json",
            Git(first, "diff", "--name-only", "main", "HEAD"));
        Assert.Equal("Main.xaml\nproject.json", Git(second, "diff", "--name-only", "main", "HEAD"));
        foreach (var repo in new[] { first, second })
        {
            Assert.Equal(branch, Git(repo, "branch", "--show-current"));
            Assert.Equal("1", Git(repo, "rev-list", "--count", "main..HEAD"));
            Assert.Empty(Git(repo, "status", "--porcelain"));
        }
        Assert.Empty(Git(remote, "for-each-ref"));
    }

    [Theory]
    [InlineData("untracked")]
    [InlineData("staged")]
    [InlineData("modified")]
    [InlineData("existing-branch")]
    [InlineData("ignored-workflow")]
    public void ABlockedSecondRepositoryLeavesBothWorkingTreesAndBranchesIntact(string reason)
    {
        var first = Repository("one", ".");
        var second = Repository("two", ".");
        var list = List(first, second);
        switch (reason)
        {
            case "untracked":
                File.WriteAllText(Path.Combine(second, "notes.txt"), "mine");
                break;
            case "staged":
                File.WriteAllText(Path.Combine(second, "notes.txt"), "mine");
                Git(second, "add", "notes.txt");
                break;
            case "modified":
                File.AppendAllText(Path.Combine(second, "Main.xaml"), "\n<!-- pending -->");
                break;
            case "existing-branch":
                Git(second, "branch", "codex/super-initialize");
                break;
            case "ignored-workflow":
                File.WriteAllText(Path.Combine(second, ".gitignore"), "Main.xaml\n");
                Git(second, "rm", "--cached", "Main.xaml");
                Git(second, "add", ".gitignore");
                Git(second, "commit", "-m", "Ignore local workflow");
                break;
        }

        string Snapshot() => Git(second, "show-ref") + Git(second, "status", "--porcelain") +
            File.ReadAllText(Path.Combine(second, "Main.xaml")) + File.ReadAllText(Path.Combine(second, "project.json"));
        var before = Snapshot();
        Run(1, "verify", "--repos", list);
        Run(2, "inject", "--repos", list, "--version", "2.0.0");
        AssertPristine(first);
        Assert.Equal("main", Git(second, "branch", "--show-current"));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void NestedProjectsSharingAnEntryPointProduceOneEdit()
    {
        var root = _root.FullName;
        Project(Path.Combine(root, "Child"));
        File.WriteAllText(Path.Combine(root, "project.json"), Manifest.Replace("Main.xaml", "Child/Main.xaml"));
        var preview = Run(0, "inject", "--tree", root, "--version", "2.0.0", "--dry-run");
        Assert.Single(preview.Output.Split('\n'), line => line.TrimEnd() == "+++ b/Child/Main.xaml");
        Run(0, "inject", "--tree", root, "--version", "2.0.0");
        Run(0, "verify", "--tree", root);
        Assert.Empty(Run(0, "inject", "--tree", root).Output);
    }

    [Fact]
    public void LinkedWorktreesCannotBothCreateTheSameBranch()
    {
        var root = Repository("main checkout", ".");
        var linked = Path.Combine(_root.FullName, "linked checkout");
        Git(root, "worktree", "add", "--detach", linked, "HEAD");
        var list = List(root, linked);
        Run(1, "verify", "--repos", list);
        Run(2, "inject", "--repos", list, "--version", "2.0.0");
        AssertPristine(root);
        AssertUnchanged(linked);
    }

    [Fact]
    public void RepositoryDoesNotClaimProjectsInNestedWorktrees()
    {
        var root = Repository("parent", ".");
        Directory.CreateDirectory(Path.Combine(root, ".git", "info"));
        File.WriteAllText(Path.Combine(root, ".git", "info", "exclude"), "child/\n");
        var nested = Repository("parent/child", ".");
        Run(0, "inject", "--repos", List(root), "--version", "2.0.0");
        Run(0, "verify", root);
        AssertPristine(nested);
        AssertUnchanged(nested);
    }

    [Fact]
    public void RejectsEmptyDuplicateNonRootAndInvalidBranchInputsBeforeEditing()
    {
        var root = Repository("repo", "nested");
        foreach (var lines in new string[][] { ["", " # comment"], [root, "./repo/"], ["repo/nested"], ["missing"] })
            Run(2, "inject", "--repos", List(lines), "--version", "2.0.0");
        foreach (var branch in new[] { "bad..name", "@{-1}", "--force" })
            Run(2, "inject", "--repos", List(root), "--version", "2.0.0", "--branch", branch);
        AssertPristine(root);
    }

    private static (string Output, string Error) Run(int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int actual = Program.Run(args, output, error);
        Assert.True(actual == expected, $"Expected {expected}, got {actual}. {output} {error}");
        return (output.ToString(), error.ToString());
    }

    private string List(params string[] lines)
    {
        string path = Path.Combine(_root.FullName, "local repos.txt");
        File.WriteAllLines(path, lines);
        return path;
    }

    private static void Project(string folder, string manifest = Manifest)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "project.json"), manifest);
        File.WriteAllText(Path.Combine(folder, "Main.xaml"), Workflow);
    }

    private static void AssertUnchanged(string folder)
    {
        Assert.Equal(Manifest, File.ReadAllText(Path.Combine(folder, "project.json")));
        Assert.Equal(Workflow, File.ReadAllText(Path.Combine(folder, "Main.xaml")));
    }

    private static void AssertPristine(string repo)
    {
        Assert.Equal("main", Git(repo, "branch", "--show-current"));
        Assert.Equal("refs/heads/main", Git(repo, "for-each-ref", "--format=%(refname)"));
        Assert.Equal("1", Git(repo, "rev-list", "--count", "HEAD"));
        Assert.Empty(Git(repo, "status", "--porcelain"));
    }

    private string Repository(string name, params string[] projects)
    {
        var root = _root.CreateSubdirectory(name).FullName;
        Git(root, "init", "--template=", "--initial-branch=main");
        // The CLI's own subprocesses need an identity and should never run user hooks or sign test commits.
        File.AppendAllText(Path.Combine(root, ".git", "config"), """

            [user]
                name = Batch Tests
                email = tests@example.invalid
            [commit]
                gpgSign = false
            [core]
                hooksPath = .git/hooks
                autocrlf = false
            [push]
                default = current

            """);
        foreach (var project in projects) Project(Path.Combine(root, project));
        Git(root, "add", ".");
        Git(root, "commit", "-m", "Before injection");
        return root;
    }

    private static string Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "empty.gitconfig");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        string error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, error);
        return output.ReplaceLineEndings("\n").Trim();
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
            foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories))
                file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }
}

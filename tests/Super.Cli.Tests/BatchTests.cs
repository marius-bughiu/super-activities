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
        AssertRejected(["inject", "--tree", root, "--version", version], "Last", reason);
    }

    private void AssertRejected(string[] inject, string location, string reason)
    {
        var root = _root.FullName;
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);

        foreach (var args in new[] { [.. inject, "--dry-run"], inject })
        {
            var result = Run(2, args);
            Assert.Empty(result.Output);
            Assert.Contains(location, result.Error);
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

    [Theory]
    [InlineData("""{"targetFramework":"Legacy","main":"Main.xaml"}""")]
    [InlineData("""{"targetFramework":" legacy ","entryPoints":[{"filePath":".\\Main.xaml"}]}""")]
    [InlineData("""{"targetFramework":"Legacy","designOptions":{"fileInfoCollection":[{"testCaseId":"abc","fileName":"Main.xaml"}]}}""")]
    public void SingleSelectionRejectsAnEntrySharedWithWindowsLegacy(string legacy)
    {
        var root = _root.FullName;
        var child = Path.Combine(root, "Child");
        Project(child, legacy);
        var parent = Path.Combine(root, "project.json");
        File.WriteAllText(parent, """{"targetFramework":"Windows","main":"Child/Main.xaml"}""");
        var owner = Path.Combine(child, "project.json");
        AssertRejected(["inject", root, "--version", "2.0.0"], owner, "Windows-Legacy");
        AssertRejected(["inject", "--tree", root, "--version", "2.0.0"], owner, "Windows-Legacy");

        Assert.Contains("Child/project.json(1) unsupported-target", Run(1, "verify", parent).Output.Replace('\\', '/'));
        using var report = JsonDocument.Parse(Run(1, "verify", root, "--json").Output);
        var project = Assert.Single(report.RootElement.GetProperty("projects").EnumerateArray());
        var finding = Assert.Single(project.GetProperty("findings").EnumerateArray());
        Assert.Equal("unsupported-target", finding.GetProperty("code").GetString());
        Assert.Equal("Child/project.json", finding.GetProperty("file").GetString());
        Assert.Contains("Studio", finding.GetProperty("message").GetString());

        using var tree = JsonDocument.Parse(Run(1, "verify", "--tree", root, "--json").Output);
        var projects = tree.RootElement.GetProperty("projects");
        Assert.Single(projects.EnumerateArray().SelectMany(p => p.GetProperty("findings").EnumerateArray()),
            f => f.GetProperty("code").GetString() == "unsupported-target");
        Assert.Equal("unsupported-target", projects[1].GetProperty("findings")[0].GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("Caf\u00e9.xaml", "Cafe\u0301.xaml")]
    [InlineData("Cafe\u0301.xaml", "Caf\u00e9.xaml")]
    [InlineData("Cafe\u0301/Main.xaml", "Caf\u00e9/Main.xaml")]
    [InlineData("Cases/Caf\u00c9.xaml", "Cases/Cafe\u0301.xaml")]
    [InlineData("\ufb01le.xaml", "file.xaml")]
    [InlineData("Strasse.xaml", "Straße.xaml")]
    [InlineData("Ca\u017fes.xaml", "Cases.xaml")]
    public void EquivalentLegacyEntryNamesBlockPreviewAndWrite(string selected, string legacy)
    {
        var root = _root.FullName;
        var child = _root.CreateSubdirectory("Child").FullName;
        var path = Path.Combine(child, selected);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Workflow);
        File.WriteAllText(Path.Combine(root, "project.json"), $$"""{"targetFramework":"Windows","main":"Child/{{selected}}"}""");
        var owner = Path.Combine(child, "project.json");
        File.WriteAllText(owner, $$"""{"targetFramework":"Legacy","main":"{{legacy}}"}""");

        AssertRejected(["inject", root, "--version", "2.0.0"], owner, "Windows-Legacy");
        AssertRejected(["inject", "--tree", root, "--version", "2.0.0"], owner, "Windows-Legacy");
        Assert.Contains("Child/project.json(1) unsupported-target", Run(1, "verify", root).Output.Replace('\\', '/'));
        using var report = JsonDocument.Parse(Run(1, "verify", root, "--json").Output);
        var finding = Assert.Single(report.RootElement.GetProperty("projects")[0].GetProperty("findings").EnumerateArray());
        Assert.Equal("unsupported-target", finding.GetProperty("code").GetString());
        Assert.Equal("Child/project.json", finding.GetProperty("file").GetString());
    }

    [Theory]
    [InlineData("Cafe\u0301.xaml", "Cafe.xaml")]
    [InlineData("Cafe\u0301.xaml", "Caf\u00e9.xaml")]
    [InlineData("Cafe\u0301/Main.xaml", "Caf\u00e9/Main.xaml")]
    [InlineData("main.xaml", "Main.xaml")]
    [InlineData("\ufb01le.xaml", "file.xaml")]
    [InlineData("Straße.xaml", "Strasse.xaml")]
    public void OnlySeparatelyStoredNamesCanBeEditedIndependently(string selected, string legacy)
    {
        var root = _root.FullName;
        var child = _root.CreateSubdirectory("Child").FullName;
        var path = Path.Combine(child, selected);
        var other = Path.Combine(child, legacy);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, Workflow);
        File.WriteAllText(Path.Combine(root, "project.json"), $$"""{"targetFramework":"Windows","main":"Child/{{selected}}"}""");
        var owner = Path.Combine(child, "project.json");
        File.WriteAllText(owner, $$"""{"targetFramework":"Legacy","main":"{{legacy}}"}""");
        if (File.Exists(path)) // The two spellings already resolve to the one file we created.
        {
            AssertRejected(["inject", root, "--version", "2.0.0"], owner, "Windows-Legacy");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Workflow);
        Assert.Contains($"+++ b/Child/{selected}", Run(0, "inject", root, "--version", "2.0.0", "--dry-run").Output);
        Run(0, "inject", root, "--version", "2.0.0");
        Assert.Equal(Workflow, File.ReadAllText(other));
        Assert.Contains("SuperInitialize", File.ReadAllText(path));
        Run(0, "verify", root);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvalidUnicodeInAnEntryPathIsAnInputError(bool nested)
    {
        var root = _root.FullName;
        const string invalid = """{"targetFramework":"Legacy","main":"private\uD800.xaml"}""";
        Project(Path.Combine(root, "Child"), nested ? invalid : Manifest);
        File.WriteAllText(Path.Combine(root, "project.json"), nested ? Manifest.Replace("Main.xaml", "Child/Main.xaml") : invalid);
        AssertRejected(["inject", root, "--version", "2.0.0"], "project.json", "Unicode");
        using var report = JsonDocument.Parse(Run(2, "verify", root, "--json").Output);
        Assert.Empty(report.RootElement.GetProperty("projects").EnumerateArray());
        Assert.DoesNotContain("private", report.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void VerificationReportsBothProblemsOnceForASharedOwnerAndChecksSupportedSiblings()
    {
        var root = _root.FullName;
        Project(root, """
            {"main":"Child/Main.xaml","entryPoints":[{"filePath":"Child/Suite/Test.xaml"},{"filePath":"Child/Suite/Main.xaml"}],
             "dependencies":{"M.Super.Extensions":"[2.0.0]"}}
            """);
        Project(Path.Combine(root, "Child"), """
            {"targetFramework":"Legacy","main":"Main.xaml","entryPoints":[{"filePath":"Suite\\Test.xaml"}],
             "dependencies":{"M.Super.Extensions":"[2.0.0]","M.Super.AppInsights.Activities":"[1.0.1]"}}
            """);
        Project(Path.Combine(root, "Child", "Suite"));
        File.WriteAllText(Path.Combine(root, "Child", "Suite", "Test.xaml"), XamlWorkflow.Parse("Test.xaml", Workflow).Inject());
        var text = Run(1, "verify", root).Output;
        Assert.Contains("incompatible-dependency", text);
        Assert.Contains("unsupported-target", text);
        Assert.Contains("SUPER-001", text);
        using var report = JsonDocument.Parse(Run(1, "verify", root, "--json").Output);
        var project = report.RootElement.GetProperty("projects")[0];
        var file = Assert.Single(project.GetProperty("files").EnumerateArray());
        Assert.Equal("Child/Suite/Main.xaml", file.GetProperty("path").GetString());
        var findings = project.GetProperty("findings").EnumerateArray();
        Assert.Equal(["unsupported-target", "incompatible-dependency", "SUPER-001"], findings.Select(f => f.GetProperty("code").GetString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"targetFramework":"Portable","main":"Main.xaml"}""")]
    [InlineData("""{"targetFramework":"Legacy","main":"Other.xaml"}""")]
    [InlineData("""{"targetFramework":"Legacy","main":"Ｍain.xaml"}""")]
    [InlineData("""{"targetFramework":"Legacy","main":"Main.xaml","designOptions":{"outputType":"Library"}}""")]
    public void SingleSelectionChecksOnlyOwnersOnTheEntryPath(string? nested)
    {
        var root = _root.CreateSubdirectory("Selected").FullName;
        File.WriteAllText(Path.Combine(_root.FullName, "project.json"), """{"targetFramework":"Legacy","main":"Selected/Child/Main.xaml"}""");
        Project(Path.Combine(root, "Unrelated"), "invalid");
        var child = Directory.CreateDirectory(Path.Combine(root, "Child")).FullName;
        var manifest = Path.Combine(child, "project.json");
        if (nested != null) File.WriteAllText(manifest, nested);
        File.WriteAllText(Path.Combine(child, "Main.xaml"), Workflow);
        File.WriteAllText(Path.Combine(root, "project.json"), """{"targetFramework":"Windows","main":"Child/Main.xaml"}""");

        Assert.Contains("+++ b/Child/Main.xaml", Run(0, "inject", root, "--version", "2.0.0", "--dry-run").Output);
        Run(0, "inject", root, "--version", "2.0.0");
        Run(0, "verify", root);
        using var report = JsonDocument.Parse(Run(0, "verify", root, "--json").Output);
        Assert.Empty(report.RootElement.GetProperty("projects")[0].GetProperty("findings").EnumerateArray());
        Assert.Equal(nested, File.Exists(manifest) ? File.ReadAllText(manifest) : null);
    }

    [Fact]
    public void NestedManifestUsesTheSameReadLimitAndLinkChecksAsTheSelectedManifest()
    {
        var root = _root.CreateSubdirectory("Selected").FullName;
        var parent = Path.Combine(root, "project.json");
        var manifest = Manifest.Replace("Main.xaml", "Child/Main.xaml");
        File.WriteAllText(parent, manifest);
        var child = Path.Combine(root, "Child");
        Project(child);
        var nested = Path.Combine(child, "project.json");
        using (var file = File.OpenWrite(nested)) file.SetLength(SourceFile.MaxBytes + 1);
        Assert.Contains("32 MiB", Run(2, "inject", root, "--version", "2.0.0").Error);
        Assert.Equal(manifest, File.ReadAllText(parent));
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.

        var outside = Path.Combine(_root.FullName, "Outside");
        Project(outside, """{"targetFramework":"Legacy","main":"Main.xaml"}""");
        File.Delete(nested);
        File.CreateSymbolicLink(nested, Path.Combine(outside, "project.json"));
        Assert.Contains("Symbolic", Run(2, "verify", root).Error);
        Directory.Delete(child, recursive: true);
        Directory.CreateSymbolicLink(child, outside);
        Assert.Contains("Symbolic", Run(2, "inject", root, "--version", "2.0.0").Error);
        Assert.Contains("Symbolic", Run(2, "verify", child + Path.DirectorySeparatorChar).Error);
        Assert.Contains("Symbolic", Run(2, "verify", "--tree", child + Path.DirectorySeparatorChar).Error);
        Assert.Equal(Workflow, File.ReadAllText(Path.Combine(outside, "Main.xaml")));
    }

    [Fact]
    public void LateConflictRollsBackTheSharedWorkflowAndBothProjects()
    {
        var root = _root.FullName;
        var child = Path.Combine(root, "Child");
        Project(child);
        var parent = Path.Combine(root, "project.json");
        var manifest = Manifest.Replace("Main.xaml", "Child/Main.xaml");
        File.WriteAllText(parent, manifest);
        var last = Path.Combine(root, "Last");
        Project(last);
        var batch = Assert.Single(Batch.Plan(Options.Parse(["inject", "--tree", root, "--version", "2.0.0"])));
        var conflict = Path.Combine(last, "Main.xaml");
        File.WriteAllText(conflict, "concurrent edit");
        Assert.Throws<InvalidDataException>(() => batch.Apply(false, TextWriter.Null));
        Assert.Equal("concurrent edit", File.ReadAllText(conflict));
        Assert.Equal(Manifest, File.ReadAllText(Path.Combine(last, "project.json")));
        Assert.Equal(manifest, File.ReadAllText(parent));
        AssertUnchanged(child);
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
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

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using Super.Cli.Review;
using Xunit;
using static Super.Cli.Tests.Review.ReviewFixture;

namespace Super.Cli.Tests.Review;

public sealed class DiffCommandTests : IDisposable
{
    private readonly ReviewFixture _folder = new();

    private static string Steps(string name) => $"<Sequence DisplayName=\"{name}\" xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" />";

    [Fact]
    public async Task TheSampleReportsEachChangeAndMatchesTheGuide()
    {
        var report = await JsonAsync(1, Sample("before"), Sample("after"));
        Assert.Equal([".objects", "Main.xaml", "project.json"], report.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()));
        Assert.Equal(["Workflows/PostInvoice.xaml"], report.GetProperty("layoutOnly").EnumerateArray().Select(path => path.GetString()));
        Assert.True(report.GetProperty("complete").GetBoolean());

        var changes = report.GetProperty("files")[1].GetProperty("changes").EnumerateArray()
            .Select(change => $"{change.GetProperty("change")} {change.GetProperty("item")} {change.GetProperty("name")}").ToArray();
        Assert.Equal(["renamed argument in_NetAmount", "added argument in_TaxRate", "changed activity Calculate total", "added activity Ask for approval above the limit",
            "added activity Log approval", "moved activity Log total"], changes);

        // The guide of the sample shows this report.
        string markdown = await DiffAsync(1, Sample("before"), Sample("after"), "--format", "markdown");
        string shown = File.ReadAllText(Path.Combine(Sample("before"), "..", "report.md")).ReplaceLineEndings("\n");
        Assert.Equal(shown[shown.IndexOf("####", StringComparison.Ordinal)..], markdown[markdown.IndexOf("####", StringComparison.Ordinal)..]);

        // Nothing differs from itself.
        Assert.Contains("no changes", await DiffAsync(0, Sample("after"), Sample("after")));
        // A workflow that only moved on the canvas.
        const string post = "Workflows/PostInvoice.xaml";
        string layout = await DiffAsync(0, Path.Combine(Sample("before"), post), Path.Combine(Sample("after"), post));
        Assert.Contains("1 other file differs only in layout", layout);
    }

    [Theory]
    [InlineData]
    [InlineData("a")]
    [InlineData("a", "b", "c")]
    [InlineData("a", "b", "--format", "html")]
    [InlineData("a", "b", "--format", "json", "--max-size", "5000")]
    [InlineData("a", "b", "--max-size", "3999")]
    [InlineData("a", "b", "--max-size", "-1")]
    [InlineData("a", "b", "--output")]
    [InlineData("a", "b", "--format", "text", "--format", "text")]
    [InlineData("a", "")]
    // None of these may reach git as an option.
    [InlineData("--output=stolen", "b")]
    [InlineData("a", "-b")]
    [InlineData("a", "b", "--commits", "--commits")]
    [InlineData("a", "b", "--format", "--commits")]
    [InlineData("a", "b", "--repository", "--upload-pack=x")]
    public async Task WrongArgumentsPrintTheUsage(params string[] args) => Assert.StartsWith("super diff <base> <head>", await DiffAsync(2, args));

    [Fact]
    public async Task HelpNamesTheExitCodes()
    {
        Assert.Contains("3 no changes, but a file", await DiffAsync(0, "--help"));
        Assert.Contains("0 success", await DigestAsync(0, "-h"));
    }

    [Fact]
    public async Task VersionsComeFromGitWithoutACheckoutOrAProgramOfTheRepository()
    {
        Copy(Sample("before"), Path.Combine(_folder.Root, "Orders"));
        // Each of these would leave a file behind if git ran it.
        string marker = Path.Combine(_folder.Root, "ran").Replace('\\', '/');
        _folder.Git("init", "--template=", "--initial-branch=main");
        foreach (var (key, value) in new[]
        {
            ("filter.evil.smudge", $"touch '{marker}'; cat"), ("filter.evil.clean", "cat"), ("filter.evil.process", ""), ("diff.evil.textconv", $"touch '{marker}'; cat"),
            ("diff.evil.command", $"touch '{marker}'; true"), ("diff.external", $"touch '{marker}'; true"), ("core.pager", $"touch '{marker}'; cat"), ("core.hooksPath", "hooks")
        }) _folder.Git("config", key, value);
        _folder.Write(".gitattributes", "*.xaml filter=evil diff=evil\n");
        foreach (string hook in new[] { "post-checkout", "reference-transaction", "post-index-change" })
        {
            string file = _folder.Write("hooks/" + hook, $"#!/bin/sh\ntouch '{marker}'\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        _folder.Git("add", ".");
        _folder.Git("-c", "core.hooksPath=none", "commit", "-m", "Before");
        _folder.Git("-c", "core.hooksPath=none", "tag", "v1");
        Copy(Sample("after"), Path.Combine(_folder.Root, "Orders"));
        _folder.Git("add", ".");
        _folder.Git("-c", "core.hooksPath=none", "commit", "-m", "After");
        // Only the commit counts, whatever the working tree has.
        _folder.Write("Orders/Main.xaml", "<broken");
        _folder.Git("config", "core.fsmonitor", $"touch '{marker}'");
        File.Delete(marker);
        string state = _folder.Git("rev-parse", "HEAD") + _folder.Git("symbolic-ref", "HEAD");

        string expected = (await JsonAsync(1, Sample("before"), Sample("after"))).GetProperty("files").ToString();
        string repository = _folder.Root;
        foreach (var (first, second) in new[] { ("v1", "main"), ("HEAD^1", "HEAD"), ("v1^{tree}", "main") })
            Assert.Equal(expected.Replace("\"path\": \"", "\"path\": \"Orders/"), (await JsonAsync(1, first, second, "--repository", repository)).GetProperty("files").ToString());
        Assert.Equal(expected, (await JsonAsync(1, "v1:Orders", "main:Orders/", "--repository", Path.Combine(repository, "Orders"))).GetProperty("files").ToString());
        Assert.Equal(expected, (await JsonAsync(1, "v1:Orders", Sample("after"), "--repository", repository)).GetProperty("files").ToString());
        // A commit next to a folder or a file is the same place in the commit.
        Copy(Sample("after"), Path.Combine(_folder.Root, "Orders"));
        Assert.Equal(expected, (await JsonAsync(1, "v1", Path.Combine(repository, "Orders"))).GetProperty("files").ToString());
        Assert.Contains("Calculate total", await DiffAsync(1, "v1", Path.Combine(repository, "Orders", "Main.xaml")));
        Assert.Contains("Calculate total", await DiffAsync(1, "v1:Orders/Main.xaml", "main:Orders/Main.xaml", "--repository", repository));

        Assert.False(File.Exists(marker), "A program of the repository ran.");
        // An ordinary git diff does run it, so the trap works.
        _folder.Git("diff", "v1", "main");
        Assert.True(File.Exists(marker));
        Assert.Equal(state, _folder.Git("rev-parse", "HEAD") + _folder.Git("symbolic-ref", "HEAD"));
    }

    // Whoever writes a branch chooses its file names. A folder must not replace the commit of the same name.
    [Fact]
    public async Task AFolderWithTheNameOfACommitNeverReplacesIt()
    {
        string root = _folder.Root;
        _folder.Git("init", "--template=", "--initial-branch=main");
        Copy(Sample("before"), Path.Combine(root, "Orders"));
        _folder.Git("add", ".");
        _folder.Git("commit", "-m", "Before");
        Copy(Sample("after"), Path.Combine(root, "Orders"));
        foreach (string name in new[] { "HEAD", "HEAD^1", "main", "other" }) _folder.Write(name + "/project.json", "{}");
        _folder.Git("add", ".");
        _folder.Git("commit", "-m", "After");

        foreach (var (before, after) in new[] { ("HEAD^1", "HEAD"), ("HEAD^1", "main") })
        {
            var (code, report) = await ProcessAsync(root, "diff", before, after, "--commits", "--repository", ".");
            Assert.Equal(1, code);
            Assert.Contains("Calculate total", report);
            Assert.Contains("HEAD/project.json added", report);
            Assert.Equal(1, (await ProcessAsync(root, "diff", before, after, "--commits")).Exit);
            // Without the option nobody can tell what the user means.
            foreach (string[] more in new string[][] { [], ["--repository", "."] })
            {
                (code, report) = await ProcessAsync(root, ["diff", before, after, .. more]);
                Assert.Equal(2, code);
                Assert.Contains("use --commits", report);
            }
        }
        Assert.Equal(2, (await ProcessAsync(root, "diff", "main", "./Orders")).Exit);
        Assert.Contains("use --commits", (await ProcessAsync(root, "diff", "main:Orders", "HEAD")).Text);
        // An exact path stays a folder, and so does a name that Git does not know.
        Assert.Equal(0, (await ProcessAsync(root, "diff", "./HEAD", "./main")).Exit);
        Assert.Equal(0, (await ProcessAsync(root, "diff", "other", "./main")).Exit);
        Assert.Equal(0, (await ProcessAsync(root, "diff", "other", Path.Combine(root, "HEAD"))).Exit);
        // The option never reads a folder.
        Assert.Contains("Git does not know", (await ProcessAsync(root, "diff", "other", "HEAD", "--commits")).Text);
    }

    [Fact]
    public async Task UnknownVersionsAndPathsFailWithoutTheirText()
    {
        _folder.Git("init", "--template=", "--initial-branch=main");
        _folder.Write("project.json", "{}");
        _folder.Git("add", ".");
        _folder.Git("commit", "-m", "One");
        foreach (var (before, after) in new[] { ("unknown", "main"), ("main:Missing", "main"), ("main:project.json", "main"), ("main^{blob}", "main"), ("main\nmain", "main"), ("", "main") })
        {
            string error = await DiffAsync(2, before, after, "--repository", _folder.Root);
            Assert.DoesNotContain("Missing", error);
        }
        string outside = Directory.CreateTempSubdirectory("Super CLI outside ").FullName;
        try { Assert.Contains("Git does not know", await DiffAsync(2, "main", "main", "--repository", outside)); }
        finally { Directory.Delete(outside); }
        Assert.Contains("two files or two folders", await DiffAsync(2, Sample("before"), Path.Combine(Sample("after"), "Main.xaml")));
        Assert.Contains("same kind", await DiffAsync(2, Path.Combine(Sample("before"), "project.json"), Path.Combine(Sample("after"), "Main.xaml")));
        Assert.Contains("Expected a XAML file", await DiffAsync(2, _folder.Write("a.txt", ""), _folder.Write("b.txt", "")));
        Assert.Contains("No XAML workflow", await DiffAsync(2, Directory.CreateDirectory(Path.Combine(_folder.Root, "x")).FullName, Directory.CreateDirectory(Path.Combine(_folder.Root, "y")).FullName));
    }

    // As text, two names that differ in a byte outside UTF-8 look the same, and one file would hide the other.
    [Fact]
    public async Task AFileNameThatIsNoTextStopsTheComparison()
    {
        _folder.Git("init", "--template=");
        string one = File.ReadAllText(Path.Combine(Sample("before"), "Main.xaml")), two = File.ReadAllText(Path.Combine(Sample("after"), "Main.xaml"));
        byte[] first = [0x80, .. ".xaml"u8], second = [0x81, .. ".xaml"u8], picture = [0x80, .. ".png"u8], name = [.. "Überweisung.xaml"u8], main = [.. "Main.xaml"u8];
        string both = Tree((first, one), (second, one));
        Assert.Contains("not valid UTF-8", await Compare(2, both, Tree((first, two), (second, one))));
        Assert.Contains("not valid UTF-8", await Compare(2, both, Tree((main, one))));
        Assert.Contains("occurs twice", await Compare(2, Tree((main, one)), Tree((main, two), (main, one))));
        Assert.Contains("occurs twice", await Compare(2, Tree((main, one)) + ":Main.xaml", Tree((main, one), (main, two)) + ":Main.xaml"));
        // Other files do not matter, and neither does the language of a name.
        Assert.Contains("Überweisung.xaml", await Compare(1, Tree((picture, "a"), (name, one)), Tree((picture, "b"), (name, two))));

        Task<string> Compare(int exit, string before, string after) => DiffAsync(exit, before, after, "--repository", _folder.Root);

        // A file system can refuse such names, so this writes the tree itself.
        string Tree(params (byte[] Name, string Content)[] files)
        {
            byte[] content = [.. files.SelectMany(file => (byte[])[.. "100644 "u8, .. file.Name, 0, .. Convert.FromHexString(_folder.Git("hash-object", "-w", _folder.Write("blob", file.Content)))])];
            File.WriteAllBytes(Path.Combine(_folder.Root, "tree"), content);
            return _folder.Git("hash-object", "-t", "tree", "-w", "--literally", "tree");
        }
    }

    [Fact]
    public async Task ALinkInACommitIsNoFile()
    {
        _folder.Git("init", "--template=", "--initial-branch=main");
        _folder.Write("Main.xaml", "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" />");
        _folder.Git("add", ".");
        string id = _folder.Git("hash-object", "-w", _folder.Write("target", "/etc/passwd"));
        _folder.Git("update-index", "--add", "--cacheinfo", $"120000,{id},Link.xaml");
        _folder.Git("update-index", "--add", "--cacheinfo", $"160000,{new string('a', 40)},Module.xaml");
        _folder.Git("commit", "-m", "Links");
        _folder.Git("tag", "one");
        _folder.Git("rm", "--cached", "Link.xaml", "Module.xaml");
        _folder.Git("commit", "-m", "No links");
        Assert.Contains("no changes", await DiffAsync(0, "one", "main", "--repository", _folder.Root));
    }

    // Only Windows separates folders with a backslash. Elsewhere these names have one, and the first file is in no folder "bin".
    [Fact]
    public async Task ABackslashInAFileNameSeparatesNothing()
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var (version, step) in new[] { ("a", "One"), ("b", "Two") })
            foreach (string name in new[] { @"bin\Main.xaml", @"Orders\Main.xaml", "Orders/Main.xaml", @"Old\Orders/Main.xaml" }) _folder.Write($"{version}/{name}", Steps(step));
        string[] all = ["Old\\Orders/Main.xaml", "Orders/Main.xaml", "Orders\\Main.xaml", "bin\\Main.xaml"];
        Assert.Equal(all, await Changed(Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b")));

        _folder.Git("init", "--template=", "--initial-branch=main");
        _folder.Git("add", ".");
        _folder.Git("commit", "-m", "Both versions");
        Assert.Equal(all, await Changed("main:a", "main:b"));
        Assert.Equal(["Main.xaml"], await Changed(@"main:a/Old\Orders", @"main:b/Old\Orders"));
        Assert.Equal([@"bin\Main.xaml"], await Changed(@"main:a/bin\Main.xaml", @"main:b/bin\Main.xaml"));

        async Task<string?[]> Changed(string before, string after) =>
            [.. (await JsonAsync(1, before, after, "--repository", _folder.Root)).GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString())];
    }

    // A branch can contain a link to any file of the computer that builds it.
    [Fact]
    public async Task ALinkAsAPathIsRefused()
    {
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        string file = _folder.Write("a/Main.xaml", Steps("One")), folder = Path.GetDirectoryName(file)!, link = Path.Combine(_folder.Root, "Link.xaml"), linked = Path.Combine(_folder.Root, "linked");
        File.CreateSymbolicLink(link, _folder.Write("b/Other.xaml", Steps("Two")));
        Directory.CreateSymbolicLink(linked, folder);
        const string reason = "The path is a symbolic link or a junction";
        Assert.Contains(reason, await DiffAsync(2, file, link));
        Assert.Contains(reason, await DiffAsync(2, link, file));
        Assert.Contains(reason, await DigestAsync(2, link));
        foreach (string path in new[] { linked, linked + Path.DirectorySeparatorChar })
        {
            Assert.Contains(reason, await DiffAsync(2, folder, path));
            Assert.Contains(reason, await DigestAsync(2, path));
        }
        // It is no file of a folder either.
        File.Move(link, Path.Combine(folder, "Link.xaml"));
        _folder.Write("c/Main.xaml", Steps("One"));
        Assert.Contains("no changes", await DiffAsync(0, Path.Combine(_folder.Root, "c"), folder));
    }

    // The same for a path that leads through a link in the project. The folders above it belong to the user.
    [Theory]
    [InlineData(".git")]
    [InlineData("project.json")]
    [InlineData("Project.JSON")]
    [InlineData(null)]
    public async Task APathThroughALinkInTheProjectIsRefused(string? marker)
    {
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        string main = _folder.Write("work/Main.xaml", Steps("One")), work = Path.GetDirectoryName(main)!, current = Path.Combine(_folder.Root, "current");
        _folder.Write("outside/Sub/Main.xaml", Steps("Two"));
        _folder.Write("outside/Sub/project.json", "{}");
        Directory.CreateSymbolicLink(Path.Combine(work, "linked"), Path.Combine(_folder.Root, "outside"));
        Directory.CreateSymbolicLink(current, work);
        const string reason = "leads through one";
        string file = Path.Combine(work, "linked", "Sub", "Main.xaml");
        if (marker != null)
        {
            File.WriteAllText(Path.Combine(work, marker), "{}");
            Assert.Contains(reason, await DigestAsync(2, file));
            Assert.Contains(reason, await DigestAsync(2, Path.GetDirectoryName(file)!));
            Assert.Contains(reason, await DiffAsync(2, main, file));
            Assert.Contains(reason, await DiffAsync(2, file, main));
        }
        // Without a project around the link, the current folder counts.
        else Assert.Contains("Two", await DigestAsync(0, file));
        var (exit, text) = await ProcessAsync(work, "digest", Path.Combine("linked", "Sub", "Main.xaml"));
        Assert.Equal((2, true), (exit, text.Contains(reason)));
        Assert.Contains("One", await DigestAsync(0, Path.Combine(current, "Main.xaml")));
    }

    // OneDrive marks its files like links, but they lead nowhere else. This one has a mark that no driver knows, so nobody can read it.
    [Fact]
    public async Task AFileWithAnotherMarkThanALinkIsNotLeftOut()
    {
        if (!OperatingSystem.IsWindows()) return;
        _folder.Write("a/Main.xaml", Steps("One"));
        var changed = new FileInfo(_folder.Write("b/Main.xaml", Steps("Two")));
        using (var file = File.OpenHandle(changed.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            const uint setReparsePoint = 0x900A4, tag = 0x42;
            byte[] mark = [.. BitConverter.GetBytes(tag), 4, 0, 0, 0, .. Guid.NewGuid().ToByteArray(), 1, 2, 3, 4];
            Assert.True(DeviceIoControl(file, setReparsePoint, mark, mark.Length, IntPtr.Zero, 0, out _, IntPtr.Zero), Marshal.GetLastPInvokeErrorMessage());
        }
        Assert.Equal((FileAttributes.ReparsePoint, false), (changed.Attributes & FileAttributes.ReparsePoint, SourceFile.IsLink(changed)));
        Assert.Contains("Not compared", await DiffAsync(3, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b")));

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
    }

    [Fact]
    public async Task ACloneWithoutTheContentIsNotFetched()
    {
        string source = Directory.CreateDirectory(Path.Combine(_folder.Root, "source")).FullName;
        GitIn(source, "init", "--template=", "--initial-branch=main");
        GitIn(source, "config", "uploadpack.allowFilter", "true");
        Copy(Sample("before"), source);
        GitIn(source, "add", ".");
        GitIn(source, "commit", "-m", "Before");
        Copy(Sample("after"), source);
        GitIn(source, "add", ".");
        GitIn(source, "commit", "-m", "After");
        GitIn(_folder.Root, "clone", "--quiet", "--no-checkout", "--filter=blob:none", new Uri(source).AbsoluteUri, "partial");
        string partial = Path.Combine(_folder.Root, "partial");
        string marker = Path.Combine(_folder.Root, "fetched").Replace('\\', '/');
        GitIn(partial, "config", "remote.origin.uploadpack", $"touch '{marker}'; git-upload-pack");
        Assert.Contains("Fetch the complete commit", await DiffAsync(2, "HEAD^1", "HEAD", "--repository", partial));
        Assert.False(File.Exists(marker), "Git started a program for a fetch.");
    }

    [Fact]
    public async Task OneBrokenFileDoesNotHideTheOthers()
    {
        string before = Path.Combine(_folder.Root, "before"), after = Path.Combine(_folder.Root, "after");
        Copy(Sample("before"), before);
        Copy(Sample("after"), after);
        _folder.Write("after/project.json", "{ \"name\": 1, \"name\": 2 }");
        _folder.Write("before/Bad.xaml", "<Secret text='x'");
        _folder.Write("after/Bad.xaml", "<!DOCTYPE a [<!ENTITY b SYSTEM 'file:///etc/passwd'>]><a>&b;</a>");
        File.WriteAllBytes(Path.Combine(after, "Bytes.xaml"), [0xFF, 0x00, 0xC3, 0x28]);
        _folder.Write("after/.objects/AAAA/.metadata", "[]");

        // The exit code reports the change, as super deps audit does. The report says that it is incomplete.
        var report = await JsonAsync(1, before, after);
        Assert.False(report.GetProperty("complete").GetBoolean());
        Assert.Equal(["Main.xaml"], report.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()));
        Assert.Equal(["head .objects/AAAA/.metadata", "base Bad.xaml", "head Bad.xaml", "head Bytes.xaml", "head project.json"],
            report.GetProperty("notCompared").EnumerateArray().Select(file => $"{file.GetProperty("version")} {file.GetProperty("path")}").OrderBy(text => text[5..], StringComparer.Ordinal));
        string text = await DiffAsync(1, before, after);
        Assert.Contains("- 'Bad.xaml' (first version): Invalid or unsupported XML.", text);
        Assert.DoesNotContain("Secret", text);

        // Without a change the code says that the answer is not certain.
        File.Copy(Path.Combine(before, "Main.xaml"), Path.Combine(after, "Main.xaml"), overwrite: true);
        Assert.Contains("no changes", await DiffAsync(3, before, after));
        Assert.Contains("**Not compared**\n", await DiffAsync(3, before, after, "--format", "markdown"));
    }

    // Another program can lock a file, or the user may not read it.
    [Fact]
    public async Task AFileThatCannotBeOpenedDoesNotHideTheOthers()
    {
        string before = Path.Combine(_folder.Root, "before"), after = Path.Combine(_folder.Root, "after");
        Copy(Sample("before"), before);
        Copy(Sample("after"), after);
        foreach (string version in new[] { "before", "after" })
        {
            _folder.Write(version + "/Locked.xaml", Steps("Same"));
            _folder.Write(version + "/Other/project.json", "{ \"name\": \"Other\" }");
            _folder.Write(version + "/.objects/A/.metadata", "{ \"Name\": \"Shop\", \"Id\": \"1\" }");
        }
        foreach (var (locked, other) in new[] { (after, "head"), (before, "base") })
        {
            using var workflow = Lock(locked, "Locked.xaml");
            using var project = Lock(locked, "Other/project.json");
            using var metadata = Lock(locked, ".objects/A/.metadata");
            var report = await JsonAsync(1, before, after);
            Assert.False(report.GetProperty("complete").GetBoolean());
            Assert.Equal(["Main.xaml", "project.json"], report.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()).Order(StringComparer.Ordinal));
            var missing = report.GetProperty("notCompared").EnumerateArray().ToArray();
            Assert.Equal([$"{other} .objects/A/.metadata", $"{other} Locked.xaml", $"{other} Other/project.json"],
                missing.Select(file => $"{file.GetProperty("version")} {file.GetProperty("path")}").Order(StringComparer.Ordinal));
            Assert.All(missing, file => Assert.Equal("The file cannot be opened. Check its permissions and whether another program locks it.", file.GetProperty("reason").GetString()));
            string text = await DiffAsync(1, before, after);
            Assert.DoesNotContain(_folder.Root, text[text.IndexOf('\n')..]);
            // One file is the whole input here.
            Assert.Contains("cannot be opened", await DiffAsync(3, Path.Combine(before, "Locked.xaml"), Path.Combine(after, "Locked.xaml")));
        }

        static FileStream Lock(string version, string path) => new(Path.Combine(version, path), FileMode.Open, FileAccess.Read, FileShare.None);
    }

    // Git ends when it cannot read an object, and the next file needs a new process.
    [Fact]
    public async Task ADamagedObjectOfGitDoesNotHideTheOthers()
    {
        _folder.Git("init", "--template=", "--initial-branch=main");
        Copy(Sample("before"), _folder.Root);
        _folder.Write("A.xaml", Steps("One"));
        _folder.Git("add", ".");
        _folder.Git("commit", "-m", "Before");
        _folder.Git("tag", "one");
        Copy(Sample("after"), _folder.Root);
        _folder.Write("A.xaml", Steps("Two"));
        _folder.Git("add", ".");
        _folder.Git("commit", "-m", "After");
        string id = _folder.Git("rev-parse", "HEAD:A.xaml"), path = Path.Combine(_folder.Root, ".git", "objects", id[..2], id[2..]);
        File.SetAttributes(path, FileAttributes.Normal);
        // The start of the object still has its kind and size.
        byte[] content = File.ReadAllBytes(path);
        File.WriteAllBytes(path, content[..(content.Length / 2)]);
        var report = await JsonAsync(1, "one", "HEAD", "--repository", _folder.Root);
        Assert.Equal([".objects", "Main.xaml", "project.json"], report.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()).Order(StringComparer.Ordinal));
        var missing = Assert.Single(report.GetProperty("notCompared").EnumerateArray());
        Assert.Equal(("head", "A.xaml", "Git stopped before it returned the file. Check the repository with git fsck."),
            (missing.GetProperty("version").GetString(), missing.GetProperty("path").GetString(), missing.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task ARenamedFileKeepsItsHistory()
    {
        string text = File.ReadAllText(Path.Combine(Sample("before"), "Main.xaml"));
        string other = File.ReadAllText(Path.Combine(Sample("before"), "Workflows", "PostInvoice.xaml"));
        _folder.Write("a/Main.xaml", text);
        _folder.Write("a/Post.xaml", other);
        _folder.Write("b/Start.xaml", text.Replace("x:Class=\"Main\"", "x:Class=\"Start\""));
        _folder.Write("b/Shared/Post.xaml", other.Replace("Log posting", "Log the posting"));
        _folder.Write("b/New.xaml", "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><WriteLine Text=\"a\" /></Sequence>");
        var report = await JsonAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"));
        Assert.Equal(["New.xaml added ", "Shared/Post.xaml renamed Post.xaml", "Start.xaml renamed Main.xaml"], report.GetProperty("files").EnumerateArray().Select(file =>
            $"{file.GetProperty("path")} {file.GetProperty("status")} {(file.TryGetProperty("oldPath", out var old) ? old : "")}"));
        Assert.Equal("Class", report.GetProperty("files")[2].GetProperty("changes")[0].GetProperty("properties")[0].GetProperty("name").GetString());

        // Without a partner both are a new and a missing file.
        File.Delete(Path.Combine(_folder.Root, "b", "Start.xaml"));
        string markdown = await DiffAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"), "--format", "markdown");
        Assert.Contains("#### `Main.xaml` removed, 4 activities\n", markdown);
        Assert.Contains("#### `New.xaml` added, 2 activities\n", markdown);
        Assert.Contains("#### `Shared/Post.xaml` (before: `Post.xaml`) renamed\n", markdown);
    }

    // Branches, cases and the steps of a flowchart have no order. A tool can write them in another one.
    [Theory]
    [InlineData("""<If DisplayName="Big" Condition="[a]">|<If.Then><WriteLine Text="1" /></If.Then>|<If.Else><WriteLine Text="2" /></If.Else>|</If>""")]
    [InlineData("""<Switch x:TypeArguments="x:String" Expression="[a]">|<WriteLine x:Key="1" Text="1" />|<WriteLine x:Key="2" Text="2" />|</Switch>""")]
    [InlineData("""<Flowchart>|<FlowStep x:Name="A"><WriteLine Text="1" /><FlowStep.Next><x:Reference>B</x:Reference></FlowStep.Next></FlowStep>|<FlowStep x:Name="B"><WriteLine Text="2" /></FlowStep>|</Flowchart>""")]
    [InlineData("""<StateMachine InitialState="{x:Reference A}">|<State x:Name="A" DisplayName="A"><State.Entry><WriteLine Text="1" /></State.Entry></State>|<State x:Name="B" DisplayName="B" IsFinal="True" />|</StateMachine>""")]
    public async Task ARenamedFileCanHaveItsPartsInAnotherOrder(string parts)
    {
        string[] part = parts.Split('|');
        Write("a/Old.xaml", part);
        Write("b/New.xaml", part[0], part[2], part[1], part[3]);
        Assert.Equal(["New.xaml renamed Old.xaml, 0 changes"], await FilesAsync());

        // The activities of a list have an order. This is another workflow.
        Write("a/Old.xaml", "<Sequence>", "<WriteLine Text=\"1\" />", "<Delay Duration=\"1\" />", "</Sequence>");
        Write("b/New.xaml", "<Sequence>", "<Delay Duration=\"1\" />", "<WriteLine Text=\"1\" />", "</Sequence>");
        Assert.Equal(["New.xaml added , 3 changes", "Old.xaml removed , 0 changes"], await FilesAsync());

        void Write(string path, params string[] content) =>
            _folder.Write(path, $"<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">{string.Concat(content)}</Activity>");
        async Task<string[]> FilesAsync() => (await JsonAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"))).GetProperty("files").EnumerateArray().Select(file =>
            $"{file.GetProperty("path")} {file.GetProperty("status")} {(file.TryGetProperty("oldPath", out var old) ? old : "")}, {file.GetProperty("changes").GetArrayLength()} changes").ToArray();
    }

    [Fact]
    public async Task ARenamedProjectKeepsItsHistory()
    {
        string a = Path.Combine(_folder.Root, "a"), b = Path.Combine(_folder.Root, "b");
        Copy(Sample("before"), Path.Combine(a, "Orders"));
        Copy(Sample("after"), Path.Combine(b, "Finance", "Invoices"));
        var sample = (await JsonAsync(1, Sample("before"), Sample("after"))).GetProperty("files").EnumerateArray().ToDictionary(file => file.GetProperty("path").GetString()!);
        var report = await JsonAsync(1, a, b);
        await CheckAsync(report);

        // Another project with the same file names moved too, and a third one is new.
        Copy(Sample("before"), Path.Combine(a, "Refunds"));
        Copy(Sample("before"), Path.Combine(b, "Finance", "Credits"));
        foreach (string file in new[] { "a/Refunds", "b/Finance/Credits" })
        {
            File.Delete(Path.Combine(_folder.Root, file, "Workflows", "PostInvoice.xaml"));
            _folder.Write(file + "/Refund.xaml", "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><WriteLine Text=\"refund\" /></Sequence>");
        }
        _folder.Write("b/Finance/New/project.json", """{ "name": "New" }""");
        report = await JsonAsync(1, a, b);
        await CheckAsync(report);
        Assert.Equal([".objects", "Main.xaml", "Refund.xaml", "project.json"], report.GetProperty("files").EnumerateArray()
            .Where(file => file.GetProperty("path").GetString()!.StartsWith("Finance/Credits/", StringComparison.Ordinal) && file.GetProperty("status").GetString() == "renamed" && file.GetProperty("changes").GetArrayLength() == 0)
            .Select(file => file.GetProperty("oldPath").GetString()!["Refunds/".Length..]));
        Assert.Equal("added", Assert.Single(report.GetProperty("files").EnumerateArray(), file => file.GetProperty("path").GetString() == "Finance/New/project.json").GetProperty("status").GetString());

        Task CheckAsync(JsonElement actual)
        {
            var files = actual.GetProperty("files").EnumerateArray().Where(file => file.GetProperty("path").GetString()!.StartsWith("Finance/Invoices/", StringComparison.Ordinal)).ToArray();
            Assert.Equal([".objects", "Main.xaml", "Workflows/PostInvoice.xaml", "project.json"], files.Select(file => file.GetProperty("oldPath").GetString()!["Orders/".Length..]));
            foreach (var file in files)
            {
                Assert.Equal("renamed", file.GetProperty("status").GetString());
                // The dependency, the selector and the activities are the same changes as without the new folder.
                string expected = sample.TryGetValue(file.GetProperty("oldPath").GetString()!["Orders/".Length..], out var same) ? same.GetProperty("changes").ToString() : "[]";
                Assert.Equal(expected, file.GetProperty("changes").ToString());
            }
            return Task.CompletedTask;
        }
    }

    // Every project starts with Main.xaml, so the name of the file says nothing about the project.
    [Fact]
    public async Task TwoMovedProjectsKeepTheirOwnWorkflows()
    {
        static string Main(string text, string more = "") => $"<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><WriteLine Text=\"{text}\" />{more}</Sequence>";
        const string step = "<Delay Duration=\"00:00:01\" />";
        foreach (string name in new[] { "Orders", "Refunds" })
        {
            _folder.Write($"a/{name}/project.json", $$"""{ "name": "{{name}}" }""");
            _folder.Write($"b/Finance/{name}/project.json", $$"""{ "name": "{{name}}", "description": "New" }""");
            _folder.Write($"a/{name}/Main.xaml", Main(name));
            _folder.Write($"b/Finance/{name}/Main.xaml", Main(name, step));
        }
        var report = await JsonAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"));
        Assert.Equal(["Finance/Orders/Main.xaml < Orders/Main.xaml: added activity Delay", "Finance/Orders/project.json < Orders/project.json: added setting description",
            "Finance/Refunds/Main.xaml < Refunds/Main.xaml: added activity Delay", "Finance/Refunds/project.json < Refunds/project.json: added setting description"], Files(report));

        // One of them also has another name. Its only workflow has a unique name now, so both still belong together.
        _folder.Write("b/Finance/Refunds/project.json", """{ "name": "Credits", "description": "New" }""");
        report = await JsonAsync(1, Path.Combine(_folder.Root, "a"), Path.Combine(_folder.Root, "b"));
        Assert.Equal("Finance/Refunds/Main.xaml < Refunds/Main.xaml: added activity Delay", Files(report)[2]);
        Assert.StartsWith("Finance/Refunds/project.json < Refunds/project.json: changed setting name", Files(report)[3]);

        static string[] Files(JsonElement report) => [.. report.GetProperty("files").EnumerateArray().Select(file =>
            $"{file.GetProperty("path")} < {(file.TryGetProperty("oldPath", out var old) ? old : "nothing")}: "
            + string.Join(", ", file.GetProperty("changes").EnumerateArray().Select(change => $"{change.GetProperty("change")} {change.GetProperty("item")} {change.GetProperty("name")}")))];
    }

    [Fact]
    public async Task ProjectsWithoutACommonWorkflowArePairedByTheirNameOnly()
    {
        _folder.Write("a/One/project.json", """{ "name": "Orders", "dependencies": { "A": "[1.0.0]" } }""");
        _folder.Write("b/Two/project.json", """{ "name": "Orders", "dependencies": { "A": "[2.0.0]" } }""");
        string a = Path.Combine(_folder.Root, "a"), b = Path.Combine(_folder.Root, "b");
        Assert.Contains("Two/project.json (before: One/project.json) renamed\n- Changed dependency 'A'\n  - Version: '[1.0.0]' -> '[2.0.0]'\n", await DiffAsync(1, a, b));
        _folder.Write("b/Two/project.json", """{ "name": "Refunds" }""");
        string text = await DiffAsync(1, a, b);
        Assert.Contains("One/project.json removed", text);
        Assert.Contains("Two/project.json added", text);
        // Both workflows left the project for different ones, so nothing says where it went.
        const string workflow = "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><WriteLine Text=\"{0}\" /></Sequence>";
        _folder.Write("a/One/A.xaml", string.Format(workflow, "a"));
        _folder.Write("a/One/B.xaml", string.Format(workflow, "b"));
        _folder.Write("b/Two/A.xaml", string.Format(workflow, "a"));
        _folder.Write("b/Three/B.xaml", string.Format(workflow, "b"));
        _folder.Write("b/Three/project.json", "{}");
        text = await DiffAsync(1, a, b);
        Assert.Contains("One/project.json removed", text);
        Assert.Contains("Two/A.xaml (before: One/A.xaml) renamed", text);
    }

    [Fact]
    public async Task AReportGoesToANewFileOnly()
    {
        string file = Path.Combine(_folder.Root, "report.md");
        Assert.Empty(await DiffAsync(1, Sample("before"), Sample("after"), "--format", "markdown", "--output", file));
        Assert.StartsWith("### Workflow changes\n", File.ReadAllText(file));
        await DiffAsync(2, Sample("before"), Sample("after"), "--output", file);
        Assert.StartsWith("### Workflow changes\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task ACancelledComparisonStops()
    {
        using var error = new StringWriter();
        Assert.Equal(2, await DiffCommand.RunAsync(["diff", Sample("before"), Sample("after")], TextWriter.Null, error, new CancellationToken(canceled: true)));
        Assert.Contains("Cancelled.", error.ToString());
    }

    [Fact]
    public async Task ProjectSettingsAndDependenciesAreCompared()
    {
        const string before = """
            { "name": "A", "dependencies": { "One": "[1.0.0]", "Two": "[1.0.0]" }, "arguments": { "input": [] },
              "entryPoints": [ { "filePath": "Main.xaml", "input": [ { "name": "in_A" } ] }, { "filePath": "Other.xaml", "input": [] } ],
              "runtimeOptions": { "isPausable": true, "excludedLoggedData": [ "Private:*", "*password*" ] }, "description": null }
            """;
        const string after = """
            { "dependencies": { "Three": "[1.0.0]", "One": "[1.1.0]" }, "name": "A", "arguments": { "input": [] },
              "entryPoints": [ { "input": [], "filePath": "Other.xaml" }, { "filePath": "Main.xaml", "input": [ { "name": "in_B" } ] } ],
              "runtimeOptions": { "excludedLoggedData": [ "Private:*" ], "isPausable": "true" }, "description": null }
            """;
        string text = await DiffAsync(1, _folder.Write("a/project.json", before), _folder.Write("b/project.json", after));
        Assert.Equal("""
            project.json
            - Added dependency 'Three'
              - Version: '[1.0.0]'
            - Changed dependency 'One'
              - Version: '[1.0.0]' -> '[1.1.0]'
            - Removed dependency 'Two'
              - Version: '[1.0.0]'
            - Changed setting 'entryPoints["Main.xaml"].input.name'
              - Value: 'in_A' -> 'in_B'
            - Removed setting 'runtimeOptions.excludedLoggedData[1]'
              - Value: '*password*'
            - Changed setting 'runtimeOptions.isPausable type'
              - Value: 'boolean' -> 'string'
            """.ReplaceLineEndings("\n"), text[(text.IndexOf("\n\n", StringComparison.Ordinal) + 2)..].TrimEnd());
        Assert.Contains("no changes", await DiffAsync(0, _folder.Write("c/project.json", before), _folder.Write("d/project.json", before.Replace("\n", "\r\n    "))));
        Assert.Contains("added, project settings", await DiffAsync(1, Directory.CreateDirectory(Path.Combine(_folder.Root, "e")).FullName, Path.Combine(_folder.Root, "c")));
    }

    // These two lists belong to files. A list with the same objects in any other place can have an order that matters.
    [Theory]
    [InlineData("""{ "entryPoints": [ @ ] }""", false)]
    [InlineData("""{ "designOptions": { "fileInfoCollection": [ @ ] } }""", false)]
    [InlineData("""{ "designOptions": { "entryPoints": [ @ ] } }""", true)]
    [InlineData("""{ "custom": { "fileInfoCollection": [ @ ] } }""", true)]
    [InlineData("""{ "designOptions.fileInfoCollection": [ @ ] }""", true)]
    [InlineData("""{ "entryPoints": [ { "filePath": "Main.xaml", "input": [ @ ] } ] }""", true)]
    public async Task OnlyEntryPointsAndTestCasesHaveNoOrder(string project, bool counts)
    {
        string Write(string folder, params string[] files) => _folder.Write(folder + "/project.json",
            project.Replace("@", string.Join(", ", files.Select(file => $$"""{ "filePath": "{{file}}", "fileName": "{{file}}" }"""))));
        string report = await DiffAsync(counts ? 1 : 0, Write("a", "A.xaml", "B.xaml"), Write("b", "B.xaml", "A.xaml"));
        Assert.Equal(counts, report.Contains("[0].fileName'\n  - Value: 'A.xaml' -> 'B.xaml'", StringComparison.Ordinal));
    }

    // Studio refuses or ignores a setting of another kind, so a list is not the same as the text inside.
    [Theory]
    [InlineData("""["Private:*"]""", "\"Private:*\"", "Changed setting 'runtimeOptions.a'\n  - Value: (list) -> 'Private:*'\n- Removed setting 'runtimeOptions.a[0]'\n  - Value: 'Private:*'")]
    [InlineData("[]", null, "Removed setting 'runtimeOptions.a'\n  - Value: (list)")]
    [InlineData(null, "[]", "Added setting 'runtimeOptions.a'\n  - Value: (list)")]
    [InlineData(null, "{}", "Added setting 'runtimeOptions.a'\n  - Value: (object)")]
    [InlineData("[]", "{}", "Changed setting 'runtimeOptions.a'\n  - Value: (list) -> (object)")]
    [InlineData("""["a", ["b"]]""", """["a", "b"]""", "Changed setting 'runtimeOptions.a[1]'\n  - Value: (list) -> 'b'\n- Removed setting 'runtimeOptions.a[1][0]'\n  - Value: 'b'")]
    [InlineData("\"\"", "null", "Changed setting 'runtimeOptions.a'\n  - Value: (empty) -> (null)")]
    [InlineData("1", "\"1\"", "Changed setting 'runtimeOptions.a type'\n  - Value: 'number' -> 'string'")]
    public async Task TheKindOfASettingCounts(string? before, string? after, string expected)
    {
        string Project(string name, string? value) => _folder.Write(name + "/project.json", $$"""{ "runtimeOptions": { {{(value == null ? "" : "\"a\": " + value)}} } }""");
        string report = await DiffAsync(1, Project("a", before), Project("b", after));
        Assert.EndsWith("project.json\n- " + expected + "\n", report);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"One\"")]
    [InlineData("[{ \"One\": \"[1.0.0]\" }]")]
    public async Task DependenciesOfAnotherKindStayVisible(string value)
    {
        string good = _folder.Write("a/project.json", """{ "dependencies": { "One": "[1.0.0]" } }"""), other = _folder.Write("b/project.json", $$"""{ "dependencies": {{value}} }""");
        string report = await DiffAsync(1, good, other);
        Assert.Contains("- Removed dependency 'One'\n", report);
        Assert.Contains("- Changed setting 'dependencies", report);
        Assert.Contains("- Added dependency 'One'\n", await DiffAsync(1, other, good));
        // No dependencies and no entry for them differ too.
        Assert.Contains("- Removed setting 'dependencies'", await DiffAsync(1, _folder.Write("a/project.json", """{ "dependencies": {} }"""), _folder.Write("b/project.json", "{}")));
    }

    [Fact]
    public void EveryChangeOfAProjectFileIsReported()
    {
        string text = """
            { "name": "A", "main": "Main.xaml", "description": null, "dependencies": { "One": "[1.0.0]", "Two": "[2.0.0]" }, "empty": {}, "arguments": { "input": [], "output": [["a"], "b"] },
              "entryPoints": [ { "filePath": "Main.xaml", "input": [ { "name": "in_A", "required": true }, { "name": "in_B" } ] }, { "filePath": "Other.xaml", "input": [] } ],
              "runtimeOptions": { "isPausable": true, "retries": 3, "excludedLoggedData": [ "Private:*", "*password*", "Private:*" ] },
              "designOptions": {
                "fileInfoCollection": [ { "fileName": "Test.xaml", "testCaseType": "TestCase" }, { "fileName": "Data.xaml", "dataVariationFilePath": "" } ],
                "entryPoints": [ { "filePath": "A.xaml" }, { "filePath": "B.xaml" } ] },
              "steps": { "fileInfoCollection": [ { "fileName": "A.xaml" }, { "fileName": "B.xaml", "steps": [ { "filePath": "C" }, { "filePath": "D" } ] } ] } }
            """;
        int count = Mutations(JsonNode.Parse(text)!).Count();
        Assert.InRange(count, 300, 2000);
        var hidden = new List<string>();
        for (int i = 0; i < count; i++)
        {
            var copy = JsonNode.Parse(text)!;
            var (name, change) = Mutations(copy).ElementAt(i);
            change();
            if (ProjectDiff.Compare(text, copy.ToJsonString()).Count == 0 || ProjectDiff.Compare(copy.ToJsonString(), text).Count == 0) hidden.Add(name);
        }
        Assert.Empty(hidden);

        static IEnumerable<(string Name, Action Change)> Mutations(JsonNode node)
        {
            if (node is JsonObject item)
                foreach (string name in item.Select(property => property.Key).ToArray())
                {
                    var value = item[name];
                    string place = $"{node.GetPath()}.{name}";
                    yield return (place + " removed", () => item.Remove(name));
                    yield return (place + " renamed", () => { item.Remove(name); item[name + "X"] = value; });
                    foreach (var other in Values(value)) yield return ($"{place} {other?.ToJsonString() ?? "null"}", () => item[name] = other);
                    if (value != null)
                        foreach (var inner in Mutations(value)) yield return inner;
                }
            if (node is not JsonArray list) yield break;
            yield return (node.GetPath() + " longer", () => list.Add("new"));
            for (int i = 0; i < list.Count; i++)
            {
                int index = i;
                var value = list[index]!;
                yield return (value.GetPath() + " removed", () => list.RemoveAt(index));
                yield return (value.GetPath() + " twice", () => list.Insert(index, value.DeepClone()));
                foreach (var other in Values(value)) yield return ($"{value.GetPath()} {other?.ToJsonString() ?? "null"}", () => list[index] = other);
                // The order of entry points and test cases has no effect. Any other list keeps its order, also one that looks like them.
                if (index > 0 && list.GetPath() is not ("$.entryPoints" or "$.designOptions.fileInfoCollection") && list[index - 1]!.ToJsonString() != value.ToJsonString()) yield return (value.GetPath() + " order", () => { list.RemoveAt(index); list.Insert(index - 1, value); });
                foreach (var inner in Mutations(value)) yield return inner;
            }
        }

        // Other values, and the same characters in another kind of value.
        static IEnumerable<JsonNode?> Values(JsonNode? value)
        {
            string text = value?.ToJsonString() ?? "null";
            return new JsonNode?[]
            {
                null, "", 0, false, new JsonObject(), new JsonArray(), text, new JsonArray(value?.DeepClone()), new JsonArray(value?.DeepClone(), value?.DeepClone()),
                new JsonObject { ["filePath"] = value?.DeepClone() }, value is JsonArray { Count: > 0 } list ? list[0]?.DeepClone() : "other"
            }.Where(other => (other?.ToJsonString() ?? "null") != text);
        }
    }

    private static void Copy(string from, string to)
    {
        foreach (string file in Directory.GetFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    public void Dispose() => _folder.Dispose();
}

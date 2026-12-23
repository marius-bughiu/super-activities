using System.Globalization;
using System.Text;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

public sealed class SecurityFileTests : IDisposable
{
    private const string First = """{"name":"résumé"}""";
    private const string Last = """{"event":"last"}""";
    private readonly DirectoryInfo _root = TemporaryFolder();

    internal static DirectoryInfo TemporaryFolder()
    {
        var folder = Directory.CreateTempSubdirectory("super-siem-");
        if (!OperatingSystem.IsMacOS()) return folder;
        // TMPDIR on macOS often includes /var, which is a symlink.
        string path = folder.Root.FullName;
        foreach (var name in folder.FullName[path.Length..].Split(Path.DirectorySeparatorChar))
        {
            var part = new DirectoryInfo(Path.Combine(path, name));
            path = part.ResolveLinkTarget(true)?.FullName ?? part.FullName;
        }
        return new DirectoryInfo(path);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private static void Write(ISink sink, params string[] records)
    {
        var pending = sink.ExportAsync([.. records.Select(record => new SinkEvent("Synthetic", new Dictionary<string, string>
        {
            ["Record"] = record, ["Other"] = "private-marker"
        }))], default);
        Assert.True(pending.IsCompletedSuccessfully);
    }

    private FileInfo[] Files => [.. _root.GetFiles("super-security-*.jsonl").OrderBy(file => file.Name, StringComparer.Ordinal)];

    private string Existing(TimeSpan age, string content = "existing")
    {
        string path = Path.Combine(_root.FullName, "super-security-" + (DateTime.UtcNow - age)
            .ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture) + $"-{Guid.NewGuid():N}.jsonl");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void OneRunAppendsCompleteLinesToOnePrivateFile()
    {
        string path = Path.Combine(_root.FullName, "équipe", "drop");
        using var sink = new SecurityFileSink(path, 10, 7);
        Assert.False(Directory.Exists(path));
        Write(sink, First, Last);
        var file = Assert.Single(new DirectoryInfo(path).GetFiles());
        Assert.Matches(@"^super-security-\d{8}T\d{13}Z-[a-f0-9]{32}\.jsonl$", file.Name);
        Assert.Equal(First + "\n" + Last + "\n", Read(file));
        Write(sink, Last);
        Assert.Equal(First + "\n" + Last + "\n" + Last + "\n", Read(file));
        Assert.Single(new DirectoryInfo(path).GetFiles());
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Assert.Equal(owner, File.GetUnixFileMode(file.FullName));
            Assert.Equal(owner | UnixFileMode.UserExecute, File.GetUnixFileMode(path));
        }
        sink.Dispose();
        Assert.Equal(Encoding.UTF8.GetBytes(First + "\n" + Last + "\n" + Last + "\n"), File.ReadAllBytes(file.FullName));
    }

    // With one file per batch, a job with steady activity pruned its own first records.
    [Fact]
    public void ABusyRunCannotPushOutItsOwnRecords()
    {
        using var sink = new SecurityFileSink(_root.FullName, maxFiles: 2, days: 7);
        for (int i = 0; i < 40; i++) Write(sink, $$"""{"n":{{i}}}""");
        Assert.Equal(Enumerable.Range(0, 40).Select(i => $$"""{"n":{{i}}}"""), Read(Assert.Single(Files)).TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public void AFullFileRollsAndTheOldestClosedFileMakesRoom()
    {
        using var sink = new SecurityFileSink(_root.FullName, maxFiles: 2, days: 7, rollBytes: 1);
        Write(sink, First);
        Write(sink, Last);
        Assert.Equal([First + "\n", Last + "\n"], Files.Select(Read));
        Write(sink, First);
        Assert.Equal([Last + "\n", First + "\n"], Files.Select(Read));
    }

    [Fact]
    public void RetentionRemovesOldFilesOfThisFamilyOnly()
    {
        string old = Existing(TimeSpan.FromDays(10));
        string recent = Existing(TimeSpan.FromDays(1));
        string[] unrelated = [old + ".bak", old.Replace("super-security-2", "super-flight-2"),
            Path.Combine(_root.FullName, "super-security-other.jsonl")];
        foreach (string path in unrelated) File.WriteAllText(path, "existing");

        using (var sink = new SecurityFileSink(_root.FullName, 3, 7)) Write(sink, First);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        using (var sink = new SecurityFileSink(_root.FullName, 1, 7)) Write(sink, Last);
        Assert.False(File.Exists(recent));
        Assert.All(unrelated, path => Assert.Equal("existing", File.ReadAllText(path)));
        Assert.Equal(unrelated.Length + 1, _root.GetFiles().Length);
    }

    [Fact]
    public void AFileThatAnotherRunStillWritesSurvivesRetention()
    {
        using var first = new SecurityFileSink(_root.FullName, 1, 7);
        Write(first, First);
        using (var second = new SecurityFileSink(_root.FullName, 1, 7)) Write(second, Last);
        Write(first, Last);
        Assert.Equal([First + "\n" + Last + "\n", Last + "\n"], Files.Select(Read));
        first.Dispose();

        using var third = new SecurityFileSink(_root.FullName, 1, 7);
        Write(third, First);
        Assert.Equal([First + "\n"], Files.Select(Read));
    }

    // Another executor cleans the same folder without sharing this process's lock. A new file must
    // look used from the moment it has a name.
    [Fact]
    public async Task RetentionInAnotherExecutorNeverFindsANewFileUnused()
    {
        using var done = new CancellationTokenSource();
        var cleaner = Task.Run(() =>
        {
            int removed = 0;
            while (!done.IsCancellationRequested) removed += Files.Count(RemoveIfUnused);
            return removed;
        });
        var runs = Enumerable.Range(0, 200).Select(_ => new SecurityFileSink(_root.FullName, 1000, 7)).ToArray();
        try { Assert.All(runs, run => Write(run, First)); }
        finally { done.Cancel(); }
        Assert.Equal(0, await cleaner);
        Assert.Equal(runs.Length, Files.Length);
        foreach (var run in runs) run.Dispose();
        Assert.Equal(runs.Length, Files.Count(RemoveIfUnused));
    }

    private static bool RemoveIfUnused(FileInfo file)
    {
        try
        {
            using var claim = OperatingSystem.IsWindows() ? null : file.Open(FileMode.Open, FileAccess.Read, FileShare.None);
            file.Delete();
            return true;
        }
        catch (IOException) { return false; }
    }

    [Fact]
    public void ACollectorCanTakeOrEmptyTheFileDuringTheRun()
    {
        using var sink = new SecurityFileSink(_root.FullName, 10, 7);
        Write(sink, First);
        var file = Assert.Single(Files);
        string collected = Path.Combine(_root.FullName, "collected");
        if (OperatingSystem.IsWindows())
        {
            // The guide tells a Windows collector to wait until the job has closed the file.
            Assert.ThrowsAny<IOException>(() => file.MoveTo(collected));
            Write(sink, Last);
            Assert.Equal(First + "\n" + Last + "\n", Read(Assert.Single(Files)));
            return;
        }
        file.MoveTo(collected);
        Write(sink, Last);
        Assert.Equal(First + "\n", File.ReadAllText(collected));
        Assert.Equal(Last + "\n", Read(Assert.Single(Files)));
        using (var stream = new FileStream(Files[0].FullName, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) stream.SetLength(0);
        Write(sink, First);
        Assert.Equal(First + "\n", Read(Assert.Single(Files)));
    }

    [Fact]
    public void CancellationPublishesNothing()
    {
        string path = Path.Combine(_root.FullName, "drop");
        using var sink = new SecurityFileSink(path, 1, 7);
        Assert.Throws<OperationCanceledException>(() =>
            { _ = sink.ExportAsync([new SinkEvent("Synthetic", new Dictionary<string, string> { ["Record"] = First })], new CancellationToken(true)); });
        Assert.Empty(_root.GetFileSystemInfos());
    }

    [Fact]
    public void AnUnusableDestinationThrowsAndChangesNothing()
    {
        string path = Path.Combine(_root.FullName, "drop");
        File.WriteAllText(path, "existing");
        using var sink = new SecurityFileSink(path, 1, 7);
        Assert.ThrowsAny<IOException>(() => Write(sink, First));
        Assert.Equal("existing", File.ReadAllText(path));
        Assert.Single(_root.GetFileSystemInfos());
    }
}

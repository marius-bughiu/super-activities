using System.Text.Json;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class FlightFilesTests : IDisposable
{
    private static readonly DateTime Now = new DateTime(2026, 10, 4, 17, 35, 29, DateTimeKind.Utc).AddTicks(1234567);
    private static readonly byte[] Record = """{"name":"résumé","events":[]}"""u8.ToArray();
    private readonly DirectoryInfo _root = TemporaryFolder();

    internal static DirectoryInfo TemporaryFolder()
    {
        var folder = Directory.CreateTempSubdirectory("super-records-");
        if (!OperatingSystem.IsMacOS()) return folder;
        // macOS commonly supplies TMPDIR via /var or /tmp, both symlinks.
        string path = folder.Root.FullName;
        foreach (var name in folder.FullName[path.Length..].Split(Path.DirectorySeparatorChar))
        {
            var part = new DirectoryInfo(Path.Combine(path, name));
            path = part.ResolveLinkTarget(true)?.FullName ?? part.FullName;
        }
        return new DirectoryInfo(path);
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void CreatesPrivateDirectoriesAndPublishesOneCompleteLineWithoutABom()
    {
        string first = Path.Combine(_root.FullName, "équipe");
        string directory = Path.Combine(first, "reports");
        string file = FlightFiles.Write(directory, Record, 10000, 3650, Now);
        Assert.Equal(file, Assert.Single(Directory.GetFileSystemEntries(directory)));
        Assert.Matches(@"^super-flight-20261004T1735291234567Z-[a-f0-9]{32}\.jsonl$", Path.GetFileName(file));
        Assert.Equal(Record.Append((byte)'\n'), File.ReadAllBytes(file));
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Assert.Equal(owner, File.GetUnixFileMode(file));
            Assert.Equal(owner | UnixFileMode.UserExecute, File.GetUnixFileMode(first));
            Assert.Equal(owner | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
        }
    }

    [Fact]
    public void OneLockedReportDoesNotUndoPublicationOrPreventOtherCleanup()
    {
        var old = new[] { Save(Now.AddDays(-8)), Save(Now.AddDays(-7)), Save(Now.AddHours(-1)) };
        int attempts = 0;
        string current = FlightFiles.Write(_root.FullName, Record, 1, 2, Now, file =>
        {
            if (++attempts == 1) throw new IOException("locked");
            file.Delete();
        });
        Assert.True(File.Exists(current));
        Assert.Equal(3, attempts);
        Assert.Single(old, File.Exists);
    }

    [Fact]
    public void AgeUsesTheRecordedUtcTimeAndKeepsTheExactBoundary()
    {
        string old = Save(Now.AddDays(-7).AddTicks(-1));
        string edge = Save(Now.AddDays(-7));
        string recent = Save(Now.AddDays(-1));
        string current = FlightFiles.Write(_root.FullName, Record, 20, 7, Now);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(edge));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(current));
    }

    [Fact]
    public void CountKeepsTheLatestTimesAndAlwaysReservesTheCurrentWrite()
    {
        string newest = Save(Now);
        string older = Save(Now.AddHours(-2));
        string current = FlightFiles.Write(_root.FullName, Record, 2, 30, Now.AddHours(-3));
        Assert.True(File.Exists(newest));
        Assert.False(File.Exists(older));
        Assert.True(File.Exists(current));
        string tied = FlightFiles.Write(_root.FullName, Record, 1, 30, Now);
        Assert.NotEqual(newest, tied);
        Assert.Equal(tied, Assert.Single(Directory.GetFiles(_root.FullName)));
    }

    [Fact]
    public void RetentionOnlyTouchesExactNamesInTheChosenDirectory()
    {
        const string prefix = "super-flight-20210101T0000000000000Z-";
        const string id = "11bce05a8c124031829facf213295425";
        var nested = _root.CreateSubdirectory("nested");
        string nestedFile = FlightFiles.Write(nested.FullName, Record, 5, 1, Now.AddYears(-1));
        string[] names =
        [
            "other.jsonl", prefix + "notes.jsonl", prefix + id + ".jsonl.bak",
            prefix + id.ToUpperInvariant() + ".jsonl", prefix + Guid.Empty.ToString("N") + ".jsonl",
            prefix.Replace("20210101", "20210230") + id + ".jsonl",
            prefix.Replace("super-flight-", "super-bundle-") + id + ".jsonl"
        ];
        foreach (string name in names) File.WriteAllText(Path.Combine(_root.FullName, name), "unrelated");
        string old = Save(Now.AddDays(-2));
        string current = FlightFiles.Write(_root.FullName, Record, 1, 1, Now);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(current));
        Assert.True(File.Exists(nestedFile));
        foreach (string name in names) Assert.Equal("unrelated", File.ReadAllText(Path.Combine(_root.FullName, name)));
    }

    [Fact]
    public async Task ConcurrentWritersNeverShareOrPartiallyPublishAFile()
    {
        string directory = Path.Combine(_root.FullName, "sessions");
        var files = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            FlightFiles.Write(directory, JsonSerializer.SerializeToUtf8Bytes(new { index = i }), 20, 1, Now))));
        Assert.Distinct(files);
        Assert.Equal(20, Directory.GetFileSystemEntries(directory).Length);
        for (int i = 0; i < files.Length; i++)
            Assert.Equal(JsonSerializer.Serialize(new { index = i }) + "\n", File.ReadAllText(files[i]));

        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() =>
            FlightFiles.Write(directory, Record, 3, 1, Now))));
        Assert.Equal(3, Directory.GetFileSystemEntries(directory).Length);
    }

    [Fact]
    public void SkipsFileLinksAndRejectsDirectoryLinksBeforeCreatingChildren()
    {
        var target = _root.CreateSubdirectory("target");
        string source = Path.Combine(target.FullName, "unrelated");
        File.WriteAllText(source, "untouched");
        string link = Path.Combine(_root.FullName, "linked");
        string alias = Path.Combine(_root.FullName, $"super-flight-20210101T0000000000000Z-{Guid.NewGuid():N}.jsonl");
        try
        {
            Directory.CreateSymbolicLink(link, target.FullName);
            File.CreateSymbolicLink(alias, source);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        catch (IOException) when (OperatingSystem.IsWindows()) { return; }

        Assert.ThrowsAny<IOException>(() => FlightFiles.Write(link, Record, 1, 1, Now));
        Assert.ThrowsAny<IOException>(() => FlightFiles.Write(Path.Combine(link, "child"), Record, 1, 1, Now));
        Assert.Equal(source, Assert.Single(Directory.GetFileSystemEntries(target.FullName)));
        FlightFiles.Write(_root.FullName, Record, 1, 1, Now);
        Assert.Equal(source, new FileInfo(alias).LinkTarget);
        Assert.Equal("untouched", File.ReadAllText(source));
    }

    [Fact]
    public void RejectsRelativeRemoteRootMalformedAndNonDirectoryDestinations()
    {
        string[] invalid = ["", " ", "relative", @"\\host\share", "//host/share", _root.Root.FullName, _root.FullName + "\0suffix"];
        foreach (string directory in invalid)
            Assert.ThrowsAny<ArgumentException>(() => FlightFiles.Write(directory, Record, 2, 3, Now));
        string regular = Path.Combine(_root.FullName, "existing");
        File.WriteAllText(regular, "unchanged");
        Assert.ThrowsAny<IOException>(() => FlightFiles.Write(regular, Record, 1, 1, Now));
        Assert.Equal("unchanged", File.ReadAllText(regular));
    }

    [Fact]
    public void InvalidBoundsOrRecordsHaveNoSideEffects()
    {
        string path = Path.Combine(_root.FullName, "new");
        foreach (var (count, days) in new[] { (0, 1), (10001, 1), (1, 0), (1, 3651) })
            Assert.Throws<ArgumentOutOfRangeException>(() => FlightFiles.Write(path, Record, count, days, Now));
        Assert.Throws<ArgumentException>(() => FlightFiles.Write(path, Record, 1, 1, Now.ToLocalTime()));
        byte[][] bad = [[], [0xff], "{}\r{}"u8.ToArray(), "{}\n"u8.ToArray(), new byte[8 * 1024 * 1024 + 1]];
        foreach (var bytes in bad)
            Assert.ThrowsAny<ArgumentException>(() => FlightFiles.Write(path, bytes, 2, 1, Now));
        Assert.False(Directory.Exists(path));
    }

    private string Save(DateTime time) => FlightFiles.Write(_root.FullName, Record, 50, 3650, time);
}

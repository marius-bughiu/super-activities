using System.Text;
using Super.Extensions;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class SegmentStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = TrailJob.TemporaryFolder();
    public void Dispose() => _root.Delete(recursive: true);

    private SegmentStore Store(long limit = 1024 * 1024) => new(PrivateFiles.Audit, Path.Combine(_root.FullName, "spool"), limit);
    private FileInfo[] Files() => _root.GetFiles("*", SearchOption.AllDirectories);

    [Fact]
    public void OnlyASegmentWithoutAWriterCanBeTakenOver()
    {
        var store = Store();
        Assert.Empty(store.Abandoned());
        using var open = store.Create();
        open.Append("{\"a\":1}\n"u8);
        var closed = store.Create();
        closed.Append("{\"b\":1}\n{\"b\":2}\n"u8);
        closed.Dispose();
        var found = Assert.Single(store.Abandoned());
        Assert.Equal("{\"b\":1}\n{\"b\":2}\n", Encoding.UTF8.GetString(found.Read()));
        // While this process has it, another one passes over it.
        Assert.Empty(store.Abandoned());
        found.Append("{\"b\":3}\n"u8);
        found.Delete();
        Assert.Single(Files());
        Assert.Equal("{\"a\":1}\n", Encoding.UTF8.GetString(open.Read()));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, Assert.Single(Files()).UnixFileMode);
    }

    [Theory]
    [InlineData("{\"a\":1}\n{\"a\":", "{\"a\":1}\n")]
    [InlineData("{\"a\":1}\n", "{\"a\":1}\n")]
    public void ALineThatWasCutOffIsReplacedByTheNextOne(string left, string complete)
    {
        var store = Store();
        store.Create().Dispose();
        File.WriteAllText(Assert.Single(Files()).FullName, left);
        using var segment = Assert.Single(store.Abandoned());
        Assert.Equal(complete, Encoding.UTF8.GetString(segment.Read()));
        segment.Append("{\"b\":1}\n"u8);
        Assert.Equal(complete + "{\"b\":1}\n", Encoding.UTF8.GetString(segment.Read()));
        Assert.Throws<ArgumentException>(() => segment.Append("{\"c\":1}"u8));
        Assert.Throws<ArgumentException>(() => segment.Append([]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#0a")]
    [InlineData("{\"b\":")]
    public void TheEndOfALongFileIsFound(string end)
    {
        var store = Store();
        store.Create().Dispose();
        string text = "{\"a\":\"" + new string('x', 9000) + "\"}\n{}\n";
        foreach (string rest in new[] { end, end.StartsWith('{') ? end + new string('y', 9000) : end })
        {
            File.WriteAllText(Assert.Single(Files()).FullName, text + rest);
            using var segment = Assert.Single(store.Abandoned());
            Assert.Equal(text, Encoding.UTF8.GetString(segment.Read()));
            Assert.Equal(end == "#0a", segment.HasMark("0a"));
        }
    }

    [Fact]
    public void AMarkIsNoContentAndLastsUntilTheNextLine()
    {
        var store = Store();
        using (var first = store.Create())
        {
            first.Append("{\"a\":1}\n"u8);
            first.Mark("0a");
            first.Mark("1b");
        }
        Assert.Equal("{\"a\":1}\n#0a#1b", File.ReadAllText(Assert.Single(Files()).FullName));
        using var segment = Assert.Single(store.Abandoned());
        Assert.Equal("{\"a\":1}\n", Encoding.UTF8.GetString(segment.Read()));
        Assert.Equal([true, true, false, false], new[] { "0a", "1b", "0", "a" }.Select(segment.HasMark));
        segment.Append("{\"b\":1}\n"u8);
        Assert.False(segment.HasMark("0a"));
        Assert.Equal("{\"a\":1}\n{\"b\":1}\n", Encoding.UTF8.GetString(segment.Read()));
    }

    [Fact]
    public void FilesWithoutACompleteLineAreRemovedAndOtherFilesAreLeftAlone()
    {
        var store = Store();
        store.Create().Dispose();
        using (var part = store.Create()) { }
        File.WriteAllText(Files()[0].FullName, "{\"a\":");
        File.WriteAllText(Path.Combine(_root.FullName, "spool", "notes.jsonl"), "{}\n");
        Assert.Empty(store.Abandoned());
        Assert.Equal("notes.jsonl", Assert.Single(Files()).Name);
    }

    [Fact]
    public void AFullStoreRefusesAnotherSegmentAndDeletesNothing()
    {
        var store = Store(limit: 10);
        using (var first = store.Create()) first.Append("{\"a\":12345}\n"u8);
        Assert.Throws<IOException>(() => store.Create());
        Assert.Single(Files());
        Assert.Single(store.Abandoned()).Delete();
        store.Create().Dispose();
    }

    private string[] Waiting(int count, DateTime latest)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root.FullName, "spool")).FullName;
        var files = Enumerable.Range(0, count).Select(index => Path.Combine(folder, $"super-audit-{latest.AddSeconds(-index):yyyyMMdd'T'HHmmssfffffff'Z'}-{Guid.NewGuid():N}.jsonl")).ToArray();
        foreach (string file in files) File.Create(file).Dispose();
        return files;
    }

    [Fact]
    public void AnOldFileThatWaitsIsNeverDeleted()
    {
        // Older than the retention of any other private file.
        string[] waiting = Waiting(3, new(2010, 3, 19, 10, 15, 30, DateTimeKind.Utc));
        Store().Create().Dispose();
        Assert.All(waiting, file => Assert.True(File.Exists(file)));
        Assert.Equal(4, Files().Length);
    }

    // Each store stands for a process, because nothing between them is shared but the folder.
    [Fact]
    public async Task ConcurrentWritersAtTheLimitDeleteNothingAndStayBelowIt()
    {
        string[] waiting = Waiting(9998, DateTime.UtcNow);
        using var start = new Barrier(8);
        var writers = Enumerable.Range(0, start.ParticipantCount).Select(_ => Task.Factory.StartNew(() =>
        {
            var store = Store();
            start.SignalAndWait();
            try { return store.Create(); }
            catch (IOException) { return null; }
        }, TaskCreationOptions.LongRunning)).ToArray();
        var created = (await Task.WhenAll(writers)).OfType<Segment>().ToList();
        var left = Files().Select(file => file.FullName).ToHashSet();
        Assert.All(waiting, file => Assert.Contains(file, left));
        Assert.InRange(created.Count, 0, 2);
        Assert.Equal(waiting.Length + created.Count, left.Count);

        // One writer alone can use what is left, and not more.
        while (created.Count < 2) created.Add(Store().Create());
        Assert.Throws<IOException>(() => Store().Create());
        Assert.Equal(10000, Files().Length);
        foreach (var segment in created) segment.Dispose();
    }

    [Fact]
    public void ANetworkFolderIsRefused() =>
        Assert.Throws<ArgumentException>(() => new SegmentStore(PrivateFiles.Audit, "//server/share", 1));
}

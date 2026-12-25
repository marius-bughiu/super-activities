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

    [Fact]
    public void ANetworkFolderIsRefused() =>
        Assert.Throws<ArgumentException>(() => new SegmentStore(PrivateFiles.Audit, "//server/share", 1));
}

using System.Text;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class FailureFilesTests : IDisposable
{
    private static readonly DateTime Now = new DateTime(2026, 10, 4, 17, 35, 29, DateTimeKind.Utc).AddTicks(1234567);
    private static readonly byte[] Record = "{}"u8.ToArray();
    private readonly DirectoryInfo _root = FlightFilesTests.TemporaryFolder();

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void PublishesOnePrivateDocumentWithAnIndependentRandomName()
    {
        string directory = Path.Combine(_root.FullName, "bundles");
        var job = Guid.NewGuid();
        var bytes = Encoding.UTF8.GetBytes($"{{\n  \"jobId\": \"{job:D}\", \"name\": \"résumé\"\n}}");
        string first = FlightFiles.WriteFailure(directory, bytes, 2, 1, Now);
        string second = FlightFiles.WriteFailure(directory, bytes, 2, 1, Now);
        Assert.NotEqual(first, second);
        Assert.Equal(2, Directory.GetFileSystemEntries(directory).Length);
        foreach (var path in new[] { first, second })
        {
            string name = Path.GetFileName(path);
            Assert.Matches(@"^super-failure-20261004T1735291234567Z-[a-f0-9]{32}\.json$", name);
            Assert.DoesNotContain(job.ToString("N"), name);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void CountAndAgeRetentionAreIndependentEvenInTheSameDirectory()
    {
        string folder = _root.FullName;
        const string stamp = "20210101T0000000000000Z-11bce05a8c124031829facf213295425";
        string[] names = ["super-failure-" + stamp + ".jsonl", "super-flight-" + stamp + ".json",
            "super-failure-" + stamp + ".json.bak", "super-failure-notes.json"];
        foreach (string name in names) File.WriteAllText(Path.Combine(folder, name), "unrelated");

        string flight = FlightFiles.Write(folder, Record, 1, 1, Now.AddDays(-10));
        string old = FlightFiles.WriteFailure(folder, Record, 2, 7, Now.AddDays(-7).AddTicks(-1));
        string edge = FlightFiles.WriteFailure(folder, Record, 2, 7, Now.AddDays(-7));
        string current = FlightFiles.WriteFailure(folder, Record, 10, 7, Now);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(edge));
        Assert.True(File.Exists(flight));

        string latest = FlightFiles.WriteFailure(folder, Record, 2, 3650, Now.AddMinutes(1));
        Assert.False(File.Exists(edge));
        Assert.True(File.Exists(flight));
        FlightFiles.Write(folder, Record, 1, 1, Now.AddDays(10));
        Assert.False(File.Exists(flight));
        Assert.True(File.Exists(current));
        Assert.True(File.Exists(latest));
        foreach (string name in names) Assert.Equal("unrelated", File.ReadAllText(Path.Combine(folder, name)));
    }

    [Fact]
    public void RequiresOneUtf8ObjectAndAnAbsoluteLocalDestination()
    {
        string path = Path.Combine(_root.FullName, "new");
        byte[][] invalid = [[], [0xff], "[]"u8.ToArray(), "{\"name\":"u8.ToArray(), "{} {}"u8.ToArray(),
            "{}\n{}"u8.ToArray(), [(byte)'{', (byte)'"', 0xff, (byte)'"', (byte)':', (byte)'1', (byte)'}']];
        foreach (var bytes in invalid)
            Assert.ThrowsAny<ArgumentException>(() => FlightFiles.WriteFailure(path, bytes, 1, 1, Now));
        Assert.Throws<ArgumentException>(() => FlightFiles.WriteFailure("relative", Record, 1, 1, Now));
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void AllowsExactlySixteenMiBWithoutExpandingTheFlightRecorderLimit()
    {
        const int limit = 16 * 1024 * 1024;
        byte[] bytes = new byte[limit + 1];
        bytes.AsSpan().Fill((byte)' ');
        Record.CopyTo(bytes, 0);
        var exact = bytes.AsMemory(0, limit);
        Assert.Throws<ArgumentException>(() => FlightFiles.WriteFailure(_root.FullName, bytes, 1, 1, Now));
        Assert.Throws<ArgumentException>(() => FlightFiles.Write(_root.FullName, exact, 1, 1, Now));
        Assert.Empty(_root.GetFileSystemInfos());
        string file = FlightFiles.WriteFailure(_root.FullName, exact, 1, 1, Now);
        Assert.Equal(limit, new FileInfo(file).Length);
    }
}

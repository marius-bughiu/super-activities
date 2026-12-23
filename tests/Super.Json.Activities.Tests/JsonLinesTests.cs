using System.Activities;
using System.Activities.Statements;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;
using static Super.Json.Activities.Tests.Workflow;

namespace Super.Json.Activities.Tests;

public sealed class JsonLinesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("super-json-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Save(string text) => Save(new UTF8Encoding(false).GetBytes(text));

    private string Save(byte[] bytes)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(path, bytes);
        return path;
    }

    internal static ReadJsonLines Reader(Action<JToken[]> action, params Activity[] more)
    {
        var records = new DelegateInArgument<JToken[]>("records");
        var steps = new Sequence { Activities = { new Callback<JToken[]>(action) { Input = new(records) } } };
        foreach (var step in more) steps.Activities.Add(step);
        return new() { Body = new() { Argument = records, Handler = steps } };
    }

    private static (long Count, List<string[]> Batches) Read(string path, int batchSize = 1000)
    {
        var batches = new List<string[]>();
        var result = Run(Reader(batch => batches.Add(Array.ConvertAll(batch, Text))), ("FilePath", path), ("BatchSize", batchSize));
        return ((long)result["RecordCount"], batches);
    }

    private static long Write(string path, object records, bool append = false) =>
        (long)Run(new WriteJsonLines(), ("FilePath", path), ("Records", records), ("Append", append))["RecordCount"];

    [Theory]
    [InlineData("1\n2\n3\n")]
    [InlineData("1\r\n2\r\n3")]
    [InlineData("\uFEFF1\n\n 2 \n \t\r\n3\n\n")]
    public void ReadsBatchesInOrder(string text)
    {
        var (count, batches) = Read(Save(text), batchSize: 2);
        Assert.Equal(3, count);
        Assert.Equal(["1", "2"], batches[0]);
        Assert.Equal(["3"], Assert.Single(batches.Skip(1)));
        Assert.Equal(3, Read(Save(text), batchSize: 3).Batches.Single().Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")]
    [InlineData("\n\r\n")]
    public void AnEmptyFileRunsNoBatch(string text)
    {
        var (count, batches) = Read(Save(text));
        Assert.Equal(0, count);
        Assert.Empty(batches);
    }

    [Fact]
    public void KeepsRecordsThatCrossTheReadBuffer()
    {
        // Multibyte text and line ends fall on every position around the 64 KiB buffer.
        var lines = Enumerable.Range(0, 3000).Select(i => $$"""{"id":{{i}},"text":"{{string.Concat(Enumerable.Repeat("é€😀", i % 23))}}","date":"2026-12-01T08:00:00Z"}""").ToArray();
        var (count, batches) = Read(Save(string.Join("\n", lines)), batchSize: 701);
        Assert.Equal(3000, count);
        Assert.Equal([701, 701, 701, 701, 196], batches.Select(batch => batch.Length));
        Assert.Equal(lines, batches.SelectMany(batch => batch));
    }

    [Fact]
    public void NamesTheLineOfAnErrorAfterTheEarlierBatches()
    {
        var batches = 0;
        var error = Assert.Throws<InvalidDataException>(() => Run(Reader(_ => batches++),
            ("FilePath", Save("1\n\n3\n{\"private-value\"}\n5\n")), ("BatchSize", 1)));
        Assert.StartsWith("Line 4 must be one JSON document", error.Message);
        Assert.DoesNotContain("private-value", error.ToString());
        Assert.Equal(2, batches);
        Assert.Contains("Line 2 is not valid UTF-8", Assert.Throws<InvalidDataException>(() => Read(Save([0x31, 0x0A, 0x22, 0xFF, 0x22]))).Message);
        Assert.Throws<FileNotFoundException>(() => Read(Path.Combine(_folder, "missing")));
        Assert.Throws<ArgumentOutOfRangeException>(() => Read(Save("1"), batchSize: 0));
        Assert.Throws<ArgumentException>(() => Read(" "));
    }

    [Fact]
    public void BoundsABatchAndALineByTheirSize()
    {
        var large = "\"" + new string('a', 6 * 1024 * 1024) + "\"";
        var sizes = new List<int>();
        Run(Reader(batch => sizes.Add(batch.Length)), ("FilePath", Save(string.Join("\n", Enumerable.Repeat(large, 5)))));
        Assert.Equal([2, 2, 1], sizes);

        // No line break at all must not load the whole file.
        var error = Assert.Throws<InvalidDataException>(() => Read(Save("1\n" + new string(' ', JsonLinesReader.MaxBytes + 1))));
        Assert.Contains("Line 2 is longer than 16777216 bytes", error.Message);

        // The line break does not count, even if two reads of 64 KiB divide it.
        var longest = "\"" + new string('a', JsonLinesReader.MaxBytes - 2) + "\"";
        foreach (var (start, end) in new[] { ("", "\n"), ("", "\r\n"), (new string(' ', 64 * 1024 - 2) + "\n", "\r\n") })
        {
            Assert.Equal(2, Read(Save($"{start}{longest}{end}2")).Count);
            Assert.Throws<InvalidDataException>(() => Read(Save($"{start} {longest}{end}2")));
        }
    }

    [Fact]
    public void WritesTheLongestLineThatCanBeRead()
    {
        var path = Path.Combine(_folder, "long.jsonl");
        var text = new string('x', JsonLinesReader.MaxBytes - 2);
        // Two quotes and the line break follow.
        JsonLinesWriter.Replace(path, new[] { new JValue(text) });
        Assert.Equal(JsonLinesReader.MaxBytes + 1, new FileInfo(path).Length);
        var reader = new JsonLinesReader(path);
        Assert.Equal(text, (string?)Assert.Single(reader.Next(2)));
        Assert.Empty(reader.Next(2));

        var error = Assert.Throws<ArgumentException>(() => JsonLinesWriter.Append(path, new[] { new JValue(text + "x") }));
        Assert.Contains("Item 1 is longer than 16777216 bytes", error.Message);
        Assert.Equal(JsonLinesReader.MaxBytes + 1, new FileInfo(path).Length);
    }

    [Fact]
    public void ClosesTheFileDuringTheBodyAndAfterAnError()
    {
        var path = Save("1\n2\n");
        Assert.Throws<IOException>(() => Run(Reader(_ =>
        {
            // An exclusive open proves that no handle is left, on Windows and through advisory locks on Unix.
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            throw new IOException("body");
        }), ("FilePath", path), ("BatchSize", 1)));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }

    [Fact]
    public void DetectsAFileThatWasRewrittenOrCutBetweenBatches()
    {
        foreach (var change in new[] { "x", "1111111\n2" })
        {
            var path = Save("1\n2\n3\n4\n");
            Assert.Contains("changed after line 2", Assert.Throws<IOException>(() => Run(Reader(_ => File.WriteAllText(path, change)),
                ("FilePath", path), ("BatchSize", 2))).Message);
        }
    }

    [Fact]
    public async Task CancellationStopsBeforeTheNextBatch()
    {
        var batches = 0;
        using var started = new ManualResetEventSlim();
        var completion = new TaskCompletionSource<WorkflowApplicationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var application = new WorkflowApplication(Reader(_ => { batches++; started.Set(); }, new Delay { Duration = TimeSpan.FromMinutes(5) }),
            new Dictionary<string, object> { ["FilePath"] = Save("1\n2\n"), ["BatchSize"] = 1 })
        {
            Completed = completion.SetResult,
            OnUnhandledException = args => { completion.TrySetException(args.UnhandledException); return UnhandledExceptionAction.Abort; }
        };
        application.Run();
        Assert.True(started.Wait(TimeSpan.FromSeconds(30)));
        application.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, (await completion.Task.WaitAsync(TimeSpan.FromSeconds(30))).CompletionState);
        Assert.Equal(1, batches);
    }

    [Fact]
    public void PreventsPersistenceInTheBody() =>
        Assert.Throws<InvalidOperationException>(() => Run(Reader(_ => { }, new Persist()), ("FilePath", Save("1\n"))));

    [Fact]
    public async Task OneWorkflowCanReadSeveralFilesAtTheSameTime()
    {
        long records = 0;
        var workflow = Reader(batch => Interlocked.Add(ref records, batch.Length));
        var counts = await Task.WhenAll(Enumerable.Range(1, 16).Select(size => Task.Run(() => (long)Run(workflow,
            ("FilePath", Save(string.Concat(Enumerable.Repeat("1\n", size * 10)))), ("BatchSize", 7))["RecordCount"])));
        Assert.Equal(Enumerable.Range(1, 16).Select(size => size * 10L), counts);
        Assert.Equal(counts.Sum(), records);
    }

    [Fact]
    public void ABodyIsRequired()
    {
        Assert.NotNull(new ReadJsonLines().Body!.Handler);
        Assert.Contains("Body", Assert.Throws<InvalidWorkflowException>(() => Run(new ReadJsonLines { Body = null }, ("FilePath", "x"))).Message);
    }

    [Fact]
    public void WritesEveryRecordTypeOnOneLine()
    {
        var path = Path.Combine(_folder, "out.jsonl");
        object[] records = ["{ \"a\" : \"line\\nbreak\" }", new JObject { ["b"] = "é" }, new Dictionary<string, object> { ["c"] = null! }, new JValue("text"), JValue.CreateNull()];
        Assert.Equal(5, Write(path, records));
        Assert.Equal("{\"a\":\"line\\nbreak\"}\n{\"b\":\"é\"}\n{\"c\":null}\n\"text\"\nnull\n", File.ReadAllText(path));
        Assert.NotEqual(0xEF, File.ReadAllBytes(path)[0]);
        Assert.Equal(5, Read(path).Count);
        Assert.Equal(2, Write(path, new JArray(1, 2)));
        Assert.Equal("1\n2\n", File.ReadAllText(path));
    }

    [Fact]
    public void AppendsAfterAnUnfinishedLineAndCreatesAMissingFile()
    {
        var path = Save("1");
        Assert.Equal(1, Write(path, new[] { "2" }, append: true));
        Assert.Equal(1, Write(path, new[] { "3" }, append: true));
        Assert.Equal("1\n2\n3\n", File.ReadAllText(path));
        path = Path.Combine(_folder, "new.jsonl");
        Write(path, new[] { "1" }, append: true);
        Assert.Equal("1\n", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedRecordLeavesThePreviousContent(bool append)
    {
        var path = Save("1");
        foreach (var bad in new object?[] { "{private-value", null, 5, new JValue("\ud800"), "\"" + new string('a', JsonLinesReader.MaxBytes) + "\"" })
        {
            var error = Assert.ThrowsAny<ArgumentException>(() => Write(path, new[] { "2", bad }, append));
            Assert.Contains("Item 2", error.Message);
            Assert.DoesNotContain("private-value", error.ToString());
            Assert.Equal("1", File.ReadAllText(path));
        }
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(200_000)]
    public void AFullDiskLeavesThePreviousContentOfAnAppend(int space)
    {
        var path = Save("1");
        using (var disk = new FullDisk(path, space))
        {
            var records = Enumerable.Range(0, 100_000).Select(i => $$"""{"id":{{i}}}""");
            Assert.Equal("The disk is full.", Assert.Throws<IOException>(() => JsonLinesWriter.Append(disk, records)).Message);
        }
        Assert.Equal("1", File.ReadAllText(path));
    }

    // Writes as much as fits and then fails, like a disk.
    private sealed class FullDisk(string path, int space) : FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, bufferSize: 0)
    {
        private int _space = space;

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            var count = Math.Min(_space, bytes.Length);
            base.Write(bytes[..count].ToArray(), 0, count);
            _space -= count;
            if (count < bytes.Length) throw new IOException("The disk is full.");
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void WriteByte(byte value) => Write([value]);
    }

    [Fact]
    public void RejectsASingleRecordInPlaceOfACollection()
    {
        var path = Path.Combine(_folder, "out.jsonl");
        foreach (var single in new object[] { "{}", new JObject { ["a"] = 1 }, new Dictionary<string, object>(), new JValue(1) })
            Assert.ThrowsAny<Exception>(() => Write(path, single));
        Assert.Throws<ArgumentException>(() => Write(path, "{}"));
        Assert.Throws<ArgumentException>(() => Write("", new[] { "{}" }));
        Assert.Throws<DirectoryNotFoundException>(() => Write(Path.Combine(_folder, "missing", "out.jsonl"), new[] { "{}" }));
        Assert.Empty(Directory.GetFiles(_folder));
    }
}

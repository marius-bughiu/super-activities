using System.Activities;
using Xunit;

namespace Super.Json.Activities.Tests;

// Other tests share the heap, so nothing may run at the same time.
[CollectionDefinition("Memory", DisableParallelization = true)]
public sealed class MemoryCollection;

[Collection("Memory")]
public sealed class JsonLinesMemoryTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("super-json-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // The default size keeps the suite fast. Set SUPER_JSON_LINES_MB=1024 for the 1 GB file of the roadmap item.
    [Fact]
    public void MemoryDoesNotGrowWithTheFile()
    {
        var size = long.Parse(Environment.GetEnvironmentVariable("SUPER_JSON_LINES_MB") ?? "48") * 1024 * 1024;
        var path = Path.Combine(_folder, "large.jsonl");
        long lines = 0;
        using (var writer = new StreamWriter(path))
        {
            for (long written = 0; written < size; lines++)
            {
                var line = $$"""{"id":{{lines}},"customer":{"name":"Synthetic customer {{lines % 977}}","city":"Cluj"},"amount":{{lines % 1000}}.25,"note":"{{new string('x', 900)}}"}""";
                writer.WriteLine(line);
                written += line.Length + 1;
            }
        }
        long batches = 0, sum = 0, peak = 0;
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var every = Math.Max(1, lines / 1000 / 20);
        var result = WorkflowInvoker.Invoke(JsonLinesTests.Reader(batch =>
        {
            sum += batch.Length;
            // The live heap holds the current batch only.
            if (batches++ % every == 0) peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - before);
        }), new Dictionary<string, object> { ["FilePath"] = path });
        Assert.Equal((lines, lines), (sum, result["RecordCount"]));
        Assert.Equal((lines + 999) / 1000, batches);
        output.WriteLine($"{lines} records in {batches} batches, {watch.Elapsed.TotalSeconds:F1} s, peak live heap {peak / 1024 / 1024} MiB");
        Assert.InRange(peak, 1, 24L * 1024 * 1024);
    }
}

using System.Activities;
using System.Data;
using Xunit;
using Xunit.Abstractions;

namespace Super.Data.Activities.Tests;

// Other tests share the heap, so nothing may run at the same time.
[CollectionDefinition("Memory", DisableParallelization = true)]
public sealed class MemoryCollection;

[Collection("Memory")]
public sealed class MemoryTests(ITestOutputHelper output) : Folder
{
    private const long Limit = 48L << 20;

    // The default keeps the suite fast. Set SUPER_DATA_MB=5120 for the 5 GB file of the roadmap item. See docs/data-files.md.
    private static readonly long Target = Math.Max(1, long.Parse(Environment.GetEnvironmentVariable("SUPER_DATA_MB") ?? "64")) << 20;

    // The folder of a test is deleted at its end. This path keeps the large file for a run on a Robot.
    private static readonly string? Kept = Environment.GetEnvironmentVariable("SUPER_DATA_FILE");

    [Fact]
    public void MemoryDoesNotGrowWithTheFile()
    {
        string small = At("small.parquet"), large = string.IsNullOrEmpty(Kept) ? At("large.parquet") : Kept;
        Write(small, Target / 8);
        Write(large, Target);
        Assert.InRange(new FileInfo(large).Length, Target, Target * 2);
        var few = Read(small);
        var many = Read(large);
        output.WriteLine($"{new FileInfo(large).Length >> 20} MiB, {many.Rows} rows, {many.Batches} batches, live heap {many.Peak >> 20} MiB, {many.PerRow:F0} bytes allocated per row, before {few.Peak >> 20} MiB and {few.PerRow:F0} bytes");
        Assert.InRange(many.Rows, few.Rows * 6, few.Rows * 9);
        Assert.Equal((many.Rows + 9999) / 10_000, many.Batches);
        Assert.InRange(many.Peak, 1, Limit);
        // The work per row stays the same, so nothing is read again or copied for each batch.
        Assert.InRange(many.PerRow, few.PerRow * 0.5, few.PerRow * 1.5);
    }

    // One row group is in memory while a file is written. Its size does not depend on the number of rows.
    [Fact]
    public async Task ConversionDoesNotLoadTheFile()
    {
        long before = GC.GetTotalMemory(forceFullCollection: true), peak = 0, lines = Target / 100;
        using (var csv = new StreamWriter(At("a.csv")))
        {
            csv.WriteLine("Id,Name,Amount");
            for (long i = 0; i < lines; i++) csv.WriteLine($"{i},Synthetic customer {i * 7919 % 100_000},{i % 1000}.25");
        }
        using (var stop = new CancellationTokenSource())
        {
            var watch = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - before);
                    await Task.Delay(50);
                }
            });
            try
            {
                var types = new Dictionary<string, string> { ["Id"] = "int64", ["Amount"] = "decimal(18,2)" };
                Assert.Equal(lines, CsvConversion.ToParquet(At("a.csv"), At("a.parquet"), new(',', true), types, default, 100_000, default));
                Assert.Equal(lines, CsvConversion.FromParquet(At("a.parquet"), At("b.csv"), new(',', true), null, default));
            }
            finally
            {
                // The collections would slow down the other tests.
                stop.Cancel();
                await watch;
            }
        }
        output.WriteLine($"{lines} rows, live heap {peak >> 20} MiB");
        Assert.InRange(peak, 0, Limit);
        Assert.Equal(new FileInfo(At("a.csv")).Length + (Environment.NewLine.Length == 1 ? lines + 1 : 0), new FileInfo(At("b.csv")).Length);
    }

    private static (long Rows, long Batches, long Peak, double PerRow) Read(string path)
    {
        long rows = 0, batches = 0, sum = 0, peak = 0;
        long before = GC.GetTotalMemory(forceFullCollection: true), allocated = GC.GetTotalAllocatedBytes(precise: true);
        var result = WorkflowInvoker.Invoke(BatchTests.Scope(path, 10_000, batch =>
        {
            foreach (DataRow row in batch.Rows) sum += (long)row["Id"] - rows++;
            // The live heap holds the current batch and one page for each column.
            if (batches++ % 5 == 0) peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - before);
        }));
        Assert.Equal((0L, rows), (sum, result["RowCount"]));
        return (rows, batches, peak, (GC.GetTotalAllocatedBytes(precise: true) - allocated) / (double)rows);
    }

    private static void Write(string path, long bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew);
        DataField[] fields = [new("Id", new(ColumnKind.Int64), false), new("Name", new(ColumnKind.String), true), new("Amount", new(ColumnKind.Double), true), new("Note", new(ColumnKind.String), true)];
        var writer = new ParquetWriter(file, fields, ParquetCompression.None, 20_000);
        var note = new string('x', 150);
        for (long i = 0; file.Position < bytes; i++) writer.Add([i, "Synthetic customer " + i % 977, i / 4.0, i % 10 == 0 ? null : note]);
        writer.Finish();
    }
}

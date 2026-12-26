using System.Activities;
using System.Activities.Expressions;
using System.Data;
using Xunit;

namespace Super.Data.Activities.Tests;

public sealed class BatchTests : Folder
{
    /// <summary>Scope that calls back for each batch.</summary>
    internal static ForEachDataBatch Scope(string path, int size, Action<DataTable> action, string[]? columns = null, string[]? text = null)
    {
        var batch = new DelegateInArgument<DataTable>("batch");
        return new ForEachDataBatch
        {
            FilePath = path,
            BatchSize = size,
            Columns = new InArgument<IEnumerable<string>>(_ => columns!),
            TextColumns = new InArgument<IEnumerable<string>>(_ => text!),
            Body = new ActivityAction<DataTable> { Argument = batch, Handler = new Callback(action) { Input = new InArgument<DataTable>(batch) } }
        };
    }

    private sealed class Callback(Action<DataTable> action) : CodeActivity
    {
        public InArgument<DataTable> Input { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => action(Input.Get(context));
    }

    private string Write(int rows, bool avro = false)
    {
        var table = new DataTable { Columns = { { "Id", typeof(int) }, { "Name", typeof(string) } } };
        for (int i = 0; i < rows; i++) table.Rows.Add(i, "Customer " + i);
        string path = At(avro ? "a.avro" : "a.parquet");
        if (avro) TableWriter.ToAvro(path, table, null, null, default, default);
        else TableWriter.ToParquet(path, table, null, default, 7, default);
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheBodyGetsEveryRowOnceInOrder(bool avro)
    {
        string path = Write(25, avro);
        var batches = new List<int[]>();
        var outputs = WorkflowInvoker.Invoke(Scope(path, 10, batch =>
        {
            batches.Add([.. batch.Rows.Cast<DataRow>().Select(row => (int)row["Id"])]);
            Assert.Equal(["Id", "Name"], batch.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
            // The file is closed, so the body can lock or rename it.
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }));
        Assert.Equal([10, 10, 5], batches.Select(batch => batch.Length));
        Assert.Equal(Enumerable.Range(0, 25), batches.SelectMany(batch => batch));
        Assert.Equal(25L, outputs["RowCount"]);
    }

    [Fact]
    public void ColumnsAndTextColumnsApply()
    {
        var rows = new List<object?>();
        WorkflowInvoker.Invoke(Scope(Write(2), 10, batch => rows.AddRange(batch.Rows.Cast<DataRow>().SelectMany(row => row.ItemArray)), ["Id"], ["Id"]));
        Assert.Equal(["0", "1"], rows);
    }

    [Fact]
    public void AnEmptyFileRunsNoBody()
    {
        int calls = 0;
        Assert.Equal(0L, WorkflowInvoker.Invoke(Scope(Write(0), 10, _ => calls++))["RowCount"]);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void WideRowsEndABatchEarly()
    {
        using var source = new ParquetSource(Write(100));
        // Each row has a number and about ten characters.
        Assert.InRange(source.ReadBatch(100, 500, default)!.Rows.Count, 20, 30);
    }

    [Fact]
    public void OnlyTextAndTheNumberOfValuesEndABatch()
    {
        var table = new DataTable();
        for (int i = 0; i < 60; i++) table.Columns.Add("C" + i, typeof(int));
        for (int i = 0; i < 100; i++) table.Rows.Add([.. Enumerable.Repeat<object>(i, 60)]);
        TableWriter.ToParquet(At("a.parquet"), table, null, default, 1000, default);
        TableWriter.ToAvro(At("a.avro"), table, null, null, default, default);
        foreach (var name in new[] { "a.parquet", "a.avro" })
        {
            using (var source = RowSource.Open(At(name), null, null)) Assert.Equal(100, source.ReadBatch(1000, 1, default)!.Rows.Count);
            using (var source = RowSource.Open(At(name), null, null)) Assert.Equal(40, source.ReadBatch(1000, 1, default, values: 2459)!.Rows.Count);
            string Problem(int rows, int values)
            {
                using var source = RowSource.Open(At(name), null, null);
                return Assert.Throws<InvalidOperationException>(() => source.ReadAll(rows, default, values)).Message;
            }
            Assert.Contains("more than 50 rows, the limit of MaxRows", Problem(50, 6000));
            Assert.Contains("more than 40 rows, and a table can have 2459 values", Problem(100, 2459));
        }
    }

    [Fact]
    public void TheLastRowCannotGoBeyondTheLimitOfATable()
    {
        var table = new DataTable { Columns = { { "Text", typeof(string) } } };
        for (int i = 0; i < 3; i++) table.Rows.Add(new string('a', 100));
        TableWriter.ToParquet(At("a.parquet"), table, null, default, 1000, default);
        DataTable All(long bytes)
        {
            using var source = RowSource.Open(At("a.parquet"), null, null);
            return source.ReadAll(10, default, bytes: bytes);
        }
        Assert.Equal(3, All(600).Rows.Count);
        Assert.Contains("more than 2 rows, and they have 1 GiB", Assert.Throws<InvalidOperationException>(() => All(599)).Message);
    }

    // The package must be able to read every file that it writes.
    [Fact]
    public void ATableWithMoreColumnsThanAReaderAcceptsIsNotWritten()
    {
        var table = new DataTable();
        for (int i = 0; i < Limits.SchemaNodes; i++) table.Columns.Add("C" + i, typeof(int));
        table.Rows.Add(table.NewRow());
        Assert.Contains("can have 9999 columns", Assert.Throws<ArgumentException>(() => TableWriter.ToParquet(At("a.parquet"), table, null, default, 1000, default)).Message);
        Assert.ThrowsAny<ArgumentException>(() => TableWriter.ToAvro(At("a.avro"), table, null, null, default, default));
        Assert.Empty(Names);
        table.Columns.RemoveAt(0);
        TableWriter.ToParquet(At("a.parquet"), table, null, default, 1000, default);
        using var source = RowSource.Open(At("a.parquet"), null, null);
        Assert.Equal(9999, source.ReadAll(10, default).Columns.Count);
    }

    [Fact]
    public void ATextWithoutARepeatedStartHasTheLimitOfAllValues()
    {
        var data = new byte[Limits.Value + 64];
        // A block of 128 numbers in four parts, one number, and the number itself.
        List<byte> head = [0x80, 0x01, 4, 1];
        for (uint length = 2 * (Limits.Value + 1u); length > 0; length >>= 7) head.Add((byte)(length & 0x7F | (length > 0x7F ? 0x80u : 0)));
        head.CopyTo(data);
        var reader = new DeltaTextReader(data, 0, data.Length, prefixes: false, 1);
        Assert.ThrowsAny<Exception>(() => reader.Next(out _).Length);
    }

    [Fact]
    public void AChangedFileStopsTheScope()
    {
        string path = Write(25);
        var error = Assert.Throws<IOException>(() => WorkflowInvoker.Invoke(Scope(path, 10, _ => Write(30))));
        Assert.Contains("changed while it was read", error.Message);
    }

    [Fact]
    public void AFailedBodyStopsTheScopeAndFreesTheFile()
    {
        string path = Write(25);
        int calls = 0;
        Assert.Throws<InvalidOperationException>(() => WorkflowInvoker.Invoke(Scope(path, 10, _ => throw new InvalidOperationException("body " + ++calls))));
        Assert.Equal(1, calls);
        File.Delete(path);
    }

    [Fact]
    public void WrongInputsFail()
    {
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(Scope(" ", 10, _ => { })));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(Scope(Write(1), 0, _ => { })));
        Assert.Throws<FileNotFoundException>(() => WorkflowInvoker.Invoke(Scope(At("none"), 10, _ => { })));
        Assert.Throws<InvalidWorkflowException>(() => WorkflowInvoker.Invoke(new ForEachDataBatch { FilePath = "a", Body = null }));
    }

    [Fact]
    public async Task CancellationStopsAfterTheCurrentBatch()
    {
        string path = Write(25);
        int calls = 0;
        WorkflowApplication? application = null;
        // The request waits until the batch has ended.
        application = new(Scope(path, 10, _ =>
        {
            if (++calls == 1) application!.BeginCancel(null, null);
        }));
        var completed = new TaskCompletionSource<ActivityInstanceState>();
        application.Completed = done => completed.TrySetResult(done.CompletionState);
        application.Run();
        Assert.Equal(ActivityInstanceState.Canceled, await completed.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(1, calls);
        File.Delete(path);
    }
}

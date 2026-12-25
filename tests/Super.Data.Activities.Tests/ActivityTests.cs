using System.Activities;
using System.Data;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Super.Data.Activities.Tests;

public sealed class ActivityTests : Folder
{
    private static InArgument<T> In<T>(T value) => new(_ => value);

    [Fact]
    public void ParquetActivitiesWriteDescribeAndRead()
    {
        var table = Make.EveryType();
        var written = WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("a.parquet"), Table = In(table), RowGroupSize = 2 });
        Assert.Equal(3L, written["RowCount"]);
        var schema = WorkflowInvoker.Invoke(new GetParquetSchema { FilePath = At("a.parquet") });
        Assert.Equal((3L, 2), (schema["RowCount"], schema["RowGroupCount"]));
        var columns = (DataTable)schema["Columns"];
        Assert.Equal(["Name", "Type", "Nullable", "NetType", "ParquetType"], columns.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
        Assert.Equal(["Span", "duration", true, "TimeSpan", "INT64"], columns.Rows[21].ItemArray);
        Assert.Equal(["Amount", "decimal(38,6)", true, "Decimal", "FIXED_LEN_BYTE_ARRAY(16) (DECIMAL)"], columns.Rows[11].ItemArray);
        // The names work as ColumnTypes.
        var types = columns.Rows.Cast<DataRow>().ToDictionary(row => (string)row["Name"], row => (string)row["Type"]);
        WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("a.parquet"), Table = In(table), ColumnTypes = In(types) });
        var read = WorkflowInvoker.Invoke(new ReadParquet { FilePath = At("a.parquet"), TextColumns = In<IEnumerable<string>>(["Amount"]), Columns = In<IEnumerable<string>>(["Amount", "Id"]) });
        Assert.Equal(["1234.560000", table.Rows[0]["Id"]], ((DataTable)read["Table"]).Rows[0].ItemArray);
        Same.Tables(table, (DataTable)WorkflowInvoker.Invoke(new ReadParquet { FilePath = At("a.parquet") })["Table"]);
    }

    [Fact]
    public void AvroActivitiesWriteAndRead()
    {
        var table = Make.Column<int>("Id", 1, null);
        WorkflowInvoker.Invoke(new WriteAvro { FilePath = At("a.avro"), Table = In(table), Compression = AvroCompression.Snappy });
        var read = WorkflowInvoker.Invoke(new ReadAvro { FilePath = At("a.avro") });
        Same.Tables(table, (DataTable)read["Table"]);
        var schema = (string)read["Schema"];
        Assert.Equal("""{"type":"record","name":"Row","fields":[{"name":"Id","type":["null","int"]}]}""", schema);
        File.WriteAllText(At("order.avsc"), schema.Replace("\"int\"", "\"long\""));
        var written = WorkflowInvoker.Invoke(new WriteAvro { FilePath = At("a.avro"), Table = In(table), SchemaFile = At("order.avsc") });
        Assert.Equal(2L, written["RowCount"]);
        Assert.Equal(1L, ((DataTable)WorkflowInvoker.Invoke(new ReadAvro { FilePath = At("a.avro") })["Table"]).Rows[0][0]);
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new WriteAvro { FilePath = At("a.avro"), Table = In(table), SchemaFile = "x", Schema = "y" }));
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new WriteAvro { FilePath = At("a.avro"), Table = In(table), Schema = schema, ColumnTypes = In(Make.Types("Id", "int32")) }));
        Assert.Contains("The Avro schema is not valid JSON", Assert.Throws<ArgumentException>(
            () => WorkflowInvoker.Invoke(new WriteAvro { FilePath = At("a.avro"), Table = In(table), Schema = "{" })).Message);
        Assert.Contains("must be a record", Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new WriteAvro { FilePath = At("a.avro"), Table = In(table), Schema = "\"int\"" })).Message);
    }

    // Names are ASCII, but the documentation and the defaults of a schema can have any text.
    [Fact]
    public void ASchemaFileIsReadWithoutReplacingBytes()
    {
        var table = Make.Column<int>("Id", 1);
        var write = new WriteAvro { FilePath = At("a.avro"), Table = In(table), SchemaFile = At("a.avsc") };
        const string schema = """{"type":"record","name":"Row","fields":[{"name":"Id","type":"int","doc":"Schlüssel"},{"name":"Note","type":"string","default":"Grüße"}]}""";
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode })
        {
            File.WriteAllText(At("a.avsc"), schema, encoding);
            WorkflowInvoker.Invoke(write);
            var read = WorkflowInvoker.Invoke(new ReadAvro { FilePath = At("a.avro") });
            Assert.Equal(schema, read["Schema"]);
            Assert.Equal([1, "Grüße"], ((DataTable)read["Table"]).Rows[0].ItemArray);
        }
        var before = File.ReadAllBytes(At("a.avro"));
        File.WriteAllText(At("a.avsc"), schema, Encoding.Latin1);
        Assert.Equal("The Avro schema file does not match its encoding. Save it as UTF-8.", Assert.Throws<InvalidDataException>(() => WorkflowInvoker.Invoke(write)).Message);
        Assert.Equal(before, File.ReadAllBytes(At("a.avro")));
        Assert.Equal(["a.avro", "a.avsc"], Names);
    }

    [Fact]
    public void AColumnThatIsNamedTwiceIsAnInputError()
    {
        var table = Make.Column<int>("Id", 1, 2);
        WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("a.parquet"), Table = In(table) });
        WorkflowInvoker.Invoke(new WriteAvro { FilePath = At("a.avro"), Table = In(table) });
        foreach (var activity in new Activity[]
        {
            new ReadParquet { FilePath = At("a.parquet"), Columns = In<IEnumerable<string>>(["Id", "Id"]) },
            new ReadAvro { FilePath = At("a.avro"), Columns = In<IEnumerable<string>>(["Id", "Id"]) },
            new ConvertParquetToCsv { SourceFile = At("a.parquet"), TargetFile = At("a.csv"), Columns = In<IEnumerable<string>>(["Id", "Id"]) }
        })
            Assert.Equal("Columns names a column twice.", Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(activity)).Message);
        Assert.False(File.Exists(At("a.csv")));
    }

    // A value in the last row fails after most of the file was written.
    [Fact]
    public void AFailedWriteKeepsTheOldFileAndLeavesNothing()
    {
        var table = Make.Column<double>("Amount", [.. Enumerable.Range(0, 60_000).Select(i => (object)(double)i), 0.5]);
        foreach (var (name, write) in new (string, Func<string, Activity>)[]
        {
            ("a.parquet", path => new WriteParquet { FilePath = path, Table = In(table), ColumnTypes = In(Make.Types("Amount", "int64")), RowGroupSize = 1000 }),
            ("a.avro", path => new WriteAvro { FilePath = path, Table = In(table), ColumnTypes = In(Make.Types("Amount", "int64")) })
        })
        {
            File.WriteAllText(At(name), "old");
            Assert.Contains("Row 60001, column 'Amount'", Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(write(At(name)))).Message);
            Assert.Equal("old", File.ReadAllText(At(name)));
        }
        Assert.Equal(["a.avro", "a.parquet"], Names);
        Assert.ThrowsAny<IOException>(() => WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("none/a.parquet"), Table = In(table) }));
    }

    [Fact]
    public void WrongInputsFail()
    {
        var table = Make.Column<int>("Id", 1);
        WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("a.parquet"), Table = In(table) });
        Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ReadParquet { FilePath = "" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(new ReadParquet { FilePath = At("a.parquet"), MaxRows = 0 }));
        Assert.Throws<ArgumentNullException>(() => WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("a.parquet"), Table = new InArgument<DataTable>(_ => null!) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("a.parquet"), Table = In(table), Compression = (ParquetCompression)9 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(new WriteParquet { FilePath = At("a.parquet"), Table = In(table), RowGroupSize = 0 }));
        Assert.Throws<InvalidDataException>(() => WorkflowInvoker.Invoke(new ReadAvro { FilePath = At("a.parquet") }));
    }

    [Fact]
    public async Task CancellationStopsALongWriteAndKeepsTheOldFile()
    {
        // Every compression step gives the cancellation time to arrive.
        var table = Make.Column<string>("Text", [.. Enumerable.Range(0, 400_000).Select(i => (object)$"Synthetic text {i * 7919L}")]);
        File.WriteAllText(At("a.parquet"), "old");
        var application = new WorkflowApplication(new WriteParquet { FilePath = At("a.parquet"), Table = In(table), Compression = ParquetCompression.Gzip, RowGroupSize = 1000 });
        var completed = new TaskCompletionSource<ActivityInstanceState>();
        application.Completed = done => completed.TrySetResult(done.CompletionState);
        application.Run();
        // The temporary file shows that the work has started.
        // Wait on this thread, because other tests can occupy the ones for a continuation until the write has ended.
        Assert.True(SpinWait.SpinUntil(() => Names.Length == 2, TimeSpan.FromSeconds(30)));
        application.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, await completed.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal("old", File.ReadAllText(At("a.parquet")));
        Assert.Equal(["a.parquet"], Names);
    }

    [Fact]
    public void EveryLongLoopChecksForCancellation()
    {
        var table = Make.Column<string>("Id", "1", "2");
        TableWriter.ToParquet(At("a.parquet"), table, null, default, 10, default);
        TableWriter.ToAvro(At("a.avro"), table, null, null, default, default);
        File.WriteAllText(At("a.csv"), "Id\n1\n2\n");
        var stop = new CancellationToken(canceled: true);
        Action[] work =
        [
            () => TableWriter.ToParquet(At("b"), table, null, default, 10, stop),
            () => TableWriter.ToAvro(At("b"), table, null, null, default, stop),
            () => { using var source = new ParquetSource(At("a.parquet")); source.ReadAll(10, stop); },
            () => { using var source = new AvroSource(At("a.avro")); source.ReadAll(10, stop); },
            () => CsvConversion.ToParquet(At("a.csv"), At("b"), new(',', true), null, default, 10, stop),
            () => CsvConversion.FromParquet(At("a.parquet"), At("b"), new(',', true), null, stop),
            () => new ParquetSource(At("a.parquet"), cancellation: stop),
            () => new AvroSource(At("a.avro"), cancellation: stop),
            () => new CsvReader(new StringReader("\n\n"), ',', stop).Read([]),
            () => YamlText.ToJson("a: 1", false, false, stop),
            () => YamlText.ToToken("[1]", stop),
            () => YamlText.FromValue("[1]", stop),
            () => TableWriter.WriteText(At("b"), "a", stop)
        ];
        Assert.All(work, one => Assert.ThrowsAny<OperationCanceledException>(one));
        Assert.False(File.Exists(At("b")));
    }

    private static async Task<ActivityInstanceState> Cancel(Activity activity, Task started, Action? release = null)
    {
        var application = new WorkflowApplication(activity);
        var completed = new TaskCompletionSource<ActivityInstanceState>();
        application.Completed = done => completed.TrySetResult(done.CompletionState);
        // A cancellation before the start is lost in the workflow runtime when an activity has arguments.
        using var idle = new SemaphoreSlim(0);
        application.Idle = _ => idle.Release();
        application.Run();
        Assert.True(await idle.WaitAsync(TimeSpan.FromSeconds(30)));
        await started.WaitAsync(TimeSpan.FromSeconds(30));
        application.Cancel();
        if (release != null)
        {
            // Cancel returns before the activity hears of it. After that, the workflow is idle again.
            Assert.True(await idle.WaitAsync(TimeSpan.FromSeconds(30)));
            release();
        }
        return await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task ACanceledWriteYamlKeepsTheOldFile()
    {
        var started = new TaskCompletionSource();
        using var release = new ManualResetEventSlim();
        // The activity reads the list while it runs, so the cancellation arrives in the middle.
        IEnumerable<string> Items()
        {
            yield return "a";
            started.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(30));
            yield return "b";
        }
        File.WriteAllText(At("a.yaml"), "old");
        Assert.Equal(ActivityInstanceState.Canceled, await Cancel(new WriteYaml { Value = In<object>(Items()), FilePath = At("a.yaml") }, started.Task, release.Set));
        Assert.Equal("old", File.ReadAllText(At("a.yaml")));
        Assert.Equal(["a.yaml"], Names);
    }

    [Fact]
    public async Task ReadingYamlStopsAtACancellation()
    {
        string text = string.Concat(Enumerable.Repeat("- a\n", 900_000));
        Assert.Equal(ActivityInstanceState.Canceled, await Cancel(new ReadYaml { Text = In(text) }, Task.CompletedTask));
        Assert.Equal(ActivityInstanceState.Canceled, await Cancel(new ConvertYamlToJson { Text = In(text) }, Task.CompletedTask));
    }

    [Fact]
    public void YamlResultsWorkWithTheJsonActivities()
    {
        var result = (JToken)WorkflowInvoker.Invoke(new ReadYaml { Text = "orders:\n- id: 7\n" })["Result"];
        Assert.Equal(7, (int)result.SelectToken("orders[0].id")!);
        Assert.Same(typeof(JToken).Assembly, result.GetType().Assembly);
    }
}

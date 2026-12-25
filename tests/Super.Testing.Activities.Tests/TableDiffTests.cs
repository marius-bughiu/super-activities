using System.Activities;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using Xunit;

namespace Super.Testing.Activities.Tests;

public sealed class TableDiffTests
{
    private static DataTable Table(string columns, params object?[][] rows)
    {
        var table = new DataTable();
        foreach (var name in columns.Split(',')) table.Columns.Add(name, typeof(object));
        foreach (var row in rows) table.Rows.Add(row);
        return table;
    }

    private static TableDiff Compare(DataTable expected, DataTable actual, string keys = "", string ignored = "", bool order = false,
        int limit = 10_000, CellRules? rules = null) =>
        TableDiff.Compare(expected, actual, new()
        {
            KeyColumns = keys.Split(',', StringSplitOptions.RemoveEmptyEntries),
            IgnoredColumns = ignored.Split(',', StringSplitOptions.RemoveEmptyEntries),
            CheckRowOrder = order,
            MaxDifferences = limit,
            Rules = rules ?? new()
        });

    private static string[] Lines(TableDiff diff) => [.. diff.Differences.Rows.Cast<DataRow>().Select(row =>
        $"{row["Kind"]}|{row["RowKey"]}|{row["Column"]}|{CellComparer.Format(row["Expected"])}|{CellComparer.Format(row["Actual"])}|{row["ExpectedRow"]}|{row["ActualRow"]}")];

    private static bool Equal(object? expected, object? actual, CellRules? rules = null)
    {
        bool one = new CellComparer(rules ?? new()).AreEqual(expected, actual);
        Assert.Equal(one, new CellComparer(rules ?? new()).AreEqual(actual, expected));
        return one;
    }

    [Fact]
    public void OneDifferentCellUnderAKeyIsTheOnlyDifference()
    {
        var expected = Table("OrderId,Customer,Total", [1, "Example A", 10m], [2, "Example B", 20m], [3, "Example C", 30m]);
        var actual = Table("OrderId,Customer,Total", [3, "Example C", 30m], [1, "Example A", 10m], [2, "Example B", 21m]);
        var diff = Compare(expected, actual, "OrderId");
        Assert.Equal(["ChangedCell|OrderId=2|Total|20|21|1|2"], Lines(diff));
        Assert.Equal(1, diff.Count);
        Assert.Equal(0, diff.DuplicateKeys);
    }

    [Fact]
    public void RowsAndColumnsOnOneSideAreNamed()
    {
        var expected = Table("Region,Id,Old,Value", ["EU", 1, "x", 1], ["EU", 2, "x", 1]);
        var actual = Table("id,region,Value,New", [1, "EU", 1, "y"], [2, "US", 1, "y"]);
        Assert.Equal([
            "MissingColumn||Old|(null)|(null)||",
            "ExtraColumn||New|(null)|(null)||",
            "MissingRow|Region=EU; Id=2||(null)|(null)|1|",
            "ExtraRow|Region=US; Id=2||(null)|(null)||1"
        ], Lines(Compare(expected, actual, "Region,Id")));
        Assert.Equal(2, Compare(expected, actual, "Region,Id", "Old,New").Count);
    }

    [Fact]
    public void WithoutKeysThePositionDecides()
    {
        var expected = Table("A", [1], [2], [3]);
        Assert.Equal(["ChangedCell|row 1|A|2|9|1|1", "MissingRow|row 2||(null)|(null)|2|"], Lines(Compare(expected, Table("A", [1], [9]))));
        Assert.Equal(["ExtraRow|row 3||(null)|(null)||3"], Lines(Compare(expected, Table("A", [1], [2], [3], [4]))));
        Assert.Equal(0, Compare(new DataTable(), new DataTable()).Count);
    }

    [Fact]
    public void DuplicateKeysArePairedInOrderAndCounted()
    {
        var expected = Table("Id,V", [1, "a"], [1, "b"], [2, "c"], [DBNull.Value, "d"]);
        var actual = Table("Id,V", [1, "a"], [2, "c"], [1, "x"], [1, "y"], [2, "z"], [DBNull.Value, "d"]);
        var diff = Compare(expected, actual, "Id");
        Assert.Equal(2, diff.DuplicateKeys);
        Assert.Equal(["ChangedCell|Id=1 [2]|V|b|x|1|2", "ExtraRow|Id=1||(null)|(null)||3", "ExtraRow|Id=2||(null)|(null)||4"], Lines(diff));
    }

    [Fact]
    public void MovedRowsAreReportedOnRequest()
    {
        var expected = Table("Id", [1], [2], [3], [4], [5]);
        var actual = Table("Id", [2], [3], [9], [1], [5], [4]);
        Assert.Equal(["ExtraRow|Id=9||(null)|(null)||2"], Lines(Compare(expected, actual, "Id")));
        var lines = Lines(Compare(expected, actual, "Id", order: true));
        // Only 1 and one of 4 and 5 have to move.
        Assert.Equal(3, lines.Length);
        Assert.Equal("MovedRow|Id=1||(null)|(null)|0|3", lines[0]);
        Assert.StartsWith("MovedRow|Id=", lines[1]);
    }

    [Fact]
    public void DeletedRowsDoNotCountAndRowNumbersStay()
    {
        var expected = Table("Id,V", [1, 1], [2, 1]);
        expected.AcceptChanges();
        expected.Rows[0].Delete();
        Assert.Equal(["ChangedCell|Id=2|V|1|5|1|0"], Lines(Compare(expected, Table("Id,V", [2, 5]), "Id")));
        Assert.Equal(0, Compare(expected, Table("Id,V", [2, 1])).Count);
    }

    [Fact]
    public void NumbersOfDifferentTypesCompareByValue()
    {
        var twice = new DataTable { Columns = { { "Id", typeof(int) }, { "V", typeof(double) } } };
        twice.Rows.Add(1, 0.1);
        Assert.Equal(0, Compare(twice, Table("Id,V", [1L, 0.1m]), "Id").Count);
        Assert.True(Equal((byte)1, 1.0));
        Assert.True(Equal(1.1F, 1.1));
        Assert.True(Equal(123456789012345678L, 123456789012345678m));
        Assert.False(Equal(9007199254740993L, 9007199254740992.0));
        Assert.True(Equal(double.NaN, double.NaN));
        Assert.True(Equal(double.PositiveInfinity, double.PositiveInfinity));
        Assert.False(Equal(double.PositiveInfinity, double.NegativeInfinity));
        Assert.False(Equal(1, "1"));
        Assert.False(Equal(1, true));
        Assert.False(Equal(0, null));
        Assert.True(Equal(0.0, -0.0));
    }

    [Fact]
    public void TolerancesIncludeTheirLimit()
    {
        var cent = new CellRules { NumericTolerance = 0.01m, DateTolerance = TimeSpan.FromSeconds(1) };
        Assert.True(Equal(10.00, 10.01, cent));
        Assert.False(Equal(10.00m, 10.0101m, cent));
        Assert.False(Equal(10.00, 10.01));
        Assert.False(Equal(decimal.MaxValue, decimal.MinValue, cent));
        Assert.True(Equal(0m, 1e-20, cent));
        Assert.False(Equal(0m, 1e-20));
        Assert.False(Equal(1e30, 1.1e30, new() { NumericTolerance = 1e27m }));
        Assert.False(Equal(double.NaN, 1.0, cent));
        var noon = new DateTime(2026, 1, 2, 12, 0, 0);
        Assert.True(Equal(noon, noon.AddSeconds(1), cent));
        Assert.False(Equal(noon, noon.AddSeconds(1.1), cent));
        Assert.False(Equal(noon, noon.AddTicks(1)));
        Assert.True(Equal(new DateOnly(2026, 1, 2), new DateTime(2026, 1, 2)));
        Assert.True(Equal(new DateTimeOffset(noon, TimeSpan.Zero), new DateTimeOffset(noon.AddHours(1), TimeSpan.FromHours(1))));
        // A key inside the tolerance is still another key.
        Assert.Equal(2, Compare(Table("Id", [1.00]), Table("Id", [1.01]), "Id", rules: cent).Count);
    }

    [Fact]
    public void TextRulesApplyToCellsAndKeys()
    {
        Assert.False(Equal("a", "A"));
        Assert.False(Equal("a", "a "));
        Assert.False(Equal("", null));
        Assert.False(Equal("", DBNull.Value));
        Assert.True(Equal(null, DBNull.Value));
        Assert.True(Equal('a', "a"));
        Assert.True(Equal("Straße", "straße", new() { IgnoreCase = true }));
        Assert.True(Equal(" a\t", "a", new() { TrimText = true }));
        Assert.True(Equal("", DBNull.Value, new() { EmptyEqualsNull = true }));
        Assert.False(Equal(" ", null, new() { EmptyEqualsNull = true }));
        Assert.True(Equal(" ", null, new() { EmptyEqualsNull = true, TrimText = true }));
        Assert.True(Equal(new byte[] { 1, 2 }, new byte[] { 1, 2 }));
        Assert.False(Equal(new byte[] { 1, 2 }, new byte[] { 1, 3 }));
        var rules = new CellRules { IgnoreCase = true, TrimText = true, EmptyEqualsNull = true };
        Assert.Equal(0, Compare(Table("Id", ["A "], [""]), Table("Id", [DBNull.Value], ["a"]), "Id", rules: rules).Count);
        Assert.Equal(4, Compare(Table("Id", ["A "], [""]), Table("Id", [DBNull.Value], ["a"]), "Id").Count);
    }

    [Fact]
    public void ConvertTextReadsTheSameWayInEveryCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var rules = new CellRules { ConvertText = true };
            Assert.True(Equal("10.50", 10.5, rules));
            Assert.True(Equal("1e30", 1e30, rules));
            Assert.False(Equal("10,50", 10.5, rules));
            Assert.False(Equal("1,050", 1050, rules));
            Assert.False(Equal("10.50", "10.5", rules));
            Assert.True(Equal("2026-01-02", new DateTime(2026, 1, 2), rules));
            Assert.True(Equal("2026-01-02 03:04:05.5", new DateTime(2026, 1, 2, 3, 4, 5, 500), rules));
            Assert.True(Equal("2026-01-02T03:04:05Z", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), rules));
            Assert.False(Equal("02.01.2026", new DateTime(2026, 1, 2), rules));
            Assert.False(Equal("text", 1, rules));

            // The key column of a file has text. A code such as 007 stays text while no table has a number there.
            Assert.Equal(0, Compare(Table("Id", ["1"], ["2.0"]), Table("Id", [2], [1L]), "Id", rules: rules).Count);
            Assert.Equal(2, Compare(Table("Id", ["007"]), Table("Id", ["7"]), "Id", rules: rules).Count);
            Assert.Equal(["ChangedCell|Id=1.5|V|2026-01-02T03:04:00|1.5|0|0"],
                Lines(Compare(Table("Id,V", [1.5, new DateTime(2026, 1, 2, 3, 4, 0)]), Table("Id,V", [1.5, 1.5]), "Id")));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void ColumnsThatDifferOnlyInCaseKeepTheirOwnPartner()
    {
        var table = Table("name,Name", ["a", "b"]);
        Assert.Equal(0, Compare(table, table.Copy()).Count);
        Assert.Equal(["MissingColumn||Name|(null)|(null)||"], Lines(Compare(table, Table("name", ["a"]))));
    }

    [Fact]
    public void WrongColumnNamesAreErrors()
    {
        var table = Table("Id", [1]);
        Assert.Contains("Expected", Assert.Throws<ArgumentException>(() => Compare(Table("X"), table, "Id")).Message);
        Assert.Contains("Actual", Assert.Throws<ArgumentException>(() => Compare(table, Table("X"), "Id")).Message);
        Assert.Contains("Idd", Assert.Throws<ArgumentException>(() => Compare(table, table, ignored: "Idd")).Message);
    }

    [Fact]
    public void AMillionCellsTakeLinearTime()
    {
        // All rows changed, in reverse order, with 5 rows per key.
        DataTable Large(int offset) => Table("Id,A,B,C,D", [.. Enumerable.Range(0, 100_000).Select(i =>
            new object?[] { offset == 0 ? i / 5 : (99_999 - i) / 5, i + offset, "text", 1.5, DBNull.Value })]);
        var (expected, actual) = (Large(0), Large(1_000_000));
        var watch = Stopwatch.StartNew();
        var diff = Compare(expected, actual, "Id", order: true, limit: 50);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(20));
        Assert.Equal((20_000, 50), (diff.DuplicateKeys, diff.Differences.Rows.Count));
        // Each cell of A changed. Within one key the 5 rows keep their order, so all others moved.
        Assert.Equal(100_000 + 100_000 - 5, diff.Count);
    }

    [Fact]
    public void ManyBinaryKeysOfTheSameLengthTakeLinearTime()
    {
        DataTable Large(int count) => Table("Version,A", [.. Enumerable.Range(0, count).Select(i =>
            new object?[] { BitConverter.GetBytes((long)i), i })]);
        var (expected, actual) = (Large(50_000), Large(49_999));
        var watch = Stopwatch.StartNew();
        var diff = Compare(expected, actual, "Version");
        // One bucket for all keys needs about a minute.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));
        var row = Assert.Single(diff.Differences.Rows.Cast<DataRow>());
        Assert.Equal(("MissingRow", "Version=0x4FC3000000000000"), (row["Kind"], row["RowKey"]));
    }

    [Fact]
    public void TheActivityReturnsTheResultAndLogsNothing()
    {
        using var job = new TestJob();
        var outputs = job.Run(new DiffDataTables
        {
            Expected = new InArgument<DataTable>(_ => Table("Id,Mail", new object?[] { 1, "ada@example.com" }, new object?[] { 2, "x" })),
            Actual = new InArgument<DataTable>(_ => Table("Id,Mail", new object?[] { 1, "grace@example.com" })),
            KeyColumns = new InArgument<IEnumerable<string>>(_ => new[] { "Id" }),
            MaxDifferences = 1
        });
        Assert.Equal((false, 2L, 0), (outputs["AreEqual"], outputs["DifferenceCount"], outputs["DuplicateKeys"]));
        var row = Assert.Single(((DataTable)outputs["Differences"]).Rows.Cast<DataRow>());
        Assert.Equal(("ada@example.com", "grace@example.com"), (row["Expected"], row["Actual"]));
        Assert.Empty(job.Messages);
        outputs = job.Run(new DiffDataTables
        {
            Expected = new InArgument<DataTable>(_ => Table("V", new object?[] { "a" })), Actual = new InArgument<DataTable>(_ => Table("V", new object?[] { "a" }))
        });
        Assert.Equal((true, 0L), (outputs["AreEqual"], outputs["DifferenceCount"]));
        Assert.Empty(((DataTable)outputs["Differences"]).Rows);
    }

    [Theory]
    [InlineData(-0.1, 0, 1, "NumericTolerance")]
    [InlineData(double.NaN, 0, 1, "NumericTolerance")]
    [InlineData(0, -1, 1, "DateTolerance")]
    [InlineData(0, 0, 0, "MaxDifferences")]
    public void InvalidLimitsAreErrors(double number, int seconds, int limit, string property)
    {
        var activity = new DiffDataTables
        {
            Expected = new InArgument<DataTable>(_ => new DataTable()), Actual = new InArgument<DataTable>(_ => new DataTable()),
            NumericTolerance = number, DateTolerance = TimeSpan.FromSeconds(seconds), MaxDifferences = limit
        };
        Assert.Equal(property, Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(activity)).ParamName);
    }

    [Fact]
    public void AMissingTableIsNamed()
    {
        var activity = new DiffDataTables { Expected = new InArgument<DataTable>(_ => null!), Actual = new InArgument<DataTable>(_ => null!) };
        Assert.Equal("Expected", Assert.Throws<ArgumentNullException>(() => WorkflowInvoker.Invoke(activity)).ParamName);
    }
}

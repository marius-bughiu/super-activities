using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Data;
using System.Globalization;
using UiPath.Core;
using Xunit;

namespace Super.Activities.Tests;

public sealed class ValidateDataTableTests
{
    [Fact]
    public void MissingColumnsAndInvalidRowsRaiseOneExceptionWithEveryProblem()
    {
        var table = Table(["OrderId", "Amount"], ["1001", "12.50"], ["1002", "private"], ["1003", "-1"], ["1004", "0.5"], [null, "7"]);
        var run = ValidationRun.Of(table, new() { ["OrderId"] = "required; unique", ["Amount"] = "number 0..", ["DueDate"] = "date", ["Currency"] = "optional" });

        Assert.Equal(string.Join(Environment.NewLine,
            "Validate Data Table found 5 problems.",
            "\"DueDate\" [missing] The column is missing.",
            "\"Currency\" [missing] The column is missing.",
            "Row 2 \"Amount\" [number] The value must be a number.",
            "Row 3 \"Amount\" [number] The value must be at least 0.",
            "Row 5 \"OrderId\" [required] The value is missing."), Assert.IsType<BusinessRuleException>(run.Failure).Message);
        Assert.False(run.IsValid);
        Assert.Equal(5, run.Errors.Length);
    }

    [Fact]
    public void ValidAndErrorRowsAreSeparatedInTheirOrder()
    {
        var table = Table(["OrderId", "Amount"], ["1001", "1"], ["1002", "x"], ["1003", "3"], [null, "-4"]);
        var run = ValidationRun.Of(table, new() { ["OrderId"] = "required", ["Amount"] = "number 0..; length ..1" }, step => step.ThrowOnInvalid = false);

        Assert.Null(run.Failure);
        Assert.Equal(["1001|1", "1003|3"], Rows(run.ValidRows));
        Assert.Equal([
            "1002|x|\"Amount\" [number] The value must be a number.",
            "|-4|\"OrderId\" [required] The value is missing. \"Amount\" [number] The value must be at least 0. \"Amount\" [length] The number of characters must be at most 1."], Rows(run.ErrorRows));
        Assert.Equal(["OrderId", "Amount", "ValidationErrors"], run.ErrorRows.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
        Assert.Equal(["2 Amount number", "4 OrderId required", "4 Amount number", "4 Amount length"], run.Failed);
    }

    [Fact]
    public void AValidTableReturnsEveryRow()
    {
        var run = ValidationRun.Of(Table(["Id"], ["1"], ["2"]), new() { ["id"] = "required; unique; integer" });
        Assert.Null(run.Failure);
        Assert.True(run.IsValid);
        Assert.Empty(run.Errors);
        Assert.Equal(["1", "2"], Rows(run.ValidRows));
        Assert.Empty(run.ErrorRows.Rows);
        Assert.Contains("ValidationErrors", run.ErrorRows.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
    }

    // Every row goes to exactly one table, whatever the data. Row numbers identify them.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ValidAndErrorRowsContainEachRowOnce(int seed)
    {
        var random = new Random(seed);
        var table = Table(["Number", "Key", "Value"], [.. Enumerable.Range(1, 500).Select(number =>
            new object?[] { number, random.Next(400), random.Next(4) switch { 0 => null, 1 => "x", _ => random.Next(100) } })]);
        static int Number(string row) => int.Parse(row.Split('|')[0]);
        var before = Rows(table);
        var run = ValidationRun.Of(table, new() { ["Number"] = "integer", ["Key"] = "unique", ["Value"] = "required; number 10.." }, step => step.ThrowOnInvalid = false);

        var (valid, invalid) = (Rows(run.ValidRows), Rows(run.ErrorRows).Select(row => row[..row.LastIndexOf('|')]).ToArray());
        Assert.NotEmpty(valid);
        Assert.NotEmpty(invalid);
        Assert.Equal(before, valid.Concat(invalid).OrderBy(Number));
        Assert.Equal(valid, valid.OrderBy(Number));
        Assert.Equal(invalid, invalid.OrderBy(Number));
        Assert.Equal(invalid.Select(row => (int?)Number(row)), run.Errors.Select(error => error.Row).Distinct());
        Assert.Equal(before, Rows(table));
    }

    // A wrong file must not pass for a short one.
    [Fact]
    public void NoRowIsValidIfAColumnIsMissingOrExtra()
    {
        var table = Table(["OrderId", "Note"], ["1001", "a"], [null, "b"]);
        var run = ValidationRun.Of(table, new() { ["OrderId"] = "required" }, step => step.ThrowOnInvalid = false);
        Assert.Equal([new("Note", null, "extra", "Column 2 is not listed in Rules."), new("OrderId", 2, "required", "The value is missing.")], run.Errors);
        Assert.Empty(run.ValidRows.Rows);
        Assert.Equal([
            "1001|a|[extra] Column 2 is not listed in Rules.",
            "|b|[extra] Column 2 is not listed in Rules. \"OrderId\" [required] The value is missing."], Rows(run.ErrorRows));

        run = ValidationRun.Of(table, new() { ["OrderId"] = "required" }, step => (step.ThrowOnInvalid, step.AllowExtraColumns) = (false, true));
        Assert.Equal(["2 OrderId required"], run.Failed);
        Assert.Equal(["1001|a"], Rows(run.ValidRows));
    }

    [Fact]
    public void EveryRowOfARepeatedKeyIsReported()
    {
        var table = Table(["OrderId", "Line", "Serial"], ["A", 1, 7], ["A", "2", "8"], ["a", 1, 7.0], ["A", 1.0m, null], ["A", "1", 9], [null, 1, 10], [null, 1, null]);
        var run = ValidationRun.Of(table, new() { ["OrderId"] = "unique line", ["Line"] = "unique LINE", ["Serial"] = "unique" });
        Assert.Equal([
            "Row 1 \"OrderId\" [unique] The combination of \"OrderId\", \"Line\" is also in row 4.",
            "Row 1 \"Serial\" [unique] The value is also in row 3.",
            "Row 3 \"Serial\" [unique] The value is also in row 1.",
            "Row 4 \"OrderId\" [unique] The combination of \"OrderId\", \"Line\" is also in row 1.",
            "Row 5 \"OrderId\" [unique] The combination of \"OrderId\", \"Line\" is also in row 1."], run.Errors.Select(error => error.ToString()));
    }

    [Fact]
    public void EqualNumbersAreTheSameKeyInEveryType()
    {
        string[] Repeated(params object[] keys) =>
            [.. ValidationRun.Of(Table(["Key"], [.. keys.Select(key => new[] { key })]), new() { ["Key"] = "unique" }).Failed];
        Assert.Equal(5, Repeated(1e15, 1_000_000_000_000_000L, 1_000_000_000_000_000.00m, 1e15f, "1000000000000000").Length);
        Assert.Equal(3, Repeated(0.00001, 0.00001m, "0.00001").Length);
        Assert.Equal(3, Repeated(0, -0.0, -0.0m).Length);
        Assert.Equal(2, Repeated(1e300, 1e300).Length);
        Assert.Equal(2, Repeated(1e-29, 1e-29f).Length);
        // Fifteen digits would not tell these two apart.
        Assert.Empty(Repeated(1234567890123456.0, 1234567890123457.0, 1234567890123458L, 1e300));
        // Neither would the 28 decimal places of Decimal.
        Assert.Empty(Repeated(0, 1e-29, 2e-29, -1e-29, 1.2345678901234567E-15, 1.2345678901234565E-15, double.Epsilon));
    }

    [Fact]
    public void AnIncompleteKeyIsNotCheckedWithoutItsMissingColumn()
    {
        var table = Table(["OrderId"], ["A"], ["A"]);
        var run = ValidationRun.Of(table, new() { ["OrderId"] = "unique k", ["Line"] = "unique k" });
        Assert.Equal(["Line missing"], run.Failed);
        Assert.Equal(["\"OrderId\": no other column has the rule unique \"k\"."],
            Assert.IsType<ArgumentException>(ValidationRun.Of(table, new() { ["OrderId"] = "unique k" }).Failure).Message.Split(Environment.NewLine)[1..]);
    }

    [Fact]
    public void TheResultTablesKeepNamesTypesAndValuesButNoConstraints()
    {
        var table = new DataTable("Orders") { Locale = CultureInfo.GetCultureInfo("de-DE"), CaseSensitive = true };
        var id = table.Columns.Add("Id", typeof(int));
        id.AutoIncrement = true;
        table.PrimaryKey = [id];
        table.Columns.Add("When", typeof(DateTime)).DateTimeMode = DataSetDateTime.Utc;
        table.Columns.Add("Tags", typeof(string[])).Caption = "Labels";
        table.Columns.Add("Name", typeof(string)).MaxLength = 3;
        table.Columns.Add("Double", typeof(int), "Id * 2").ReadOnly = true;
        table.Columns.Add("ValidationErrors", typeof(string));
        var (when, tags) = (new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), new[] { "a" });
        table.Rows.Add(5, when, tags, "abc", null, "theirs");
        table.Rows.Add(6, DBNull.Value, null, null, null, null);
        table.AcceptChanges();
        var run = ValidationRun.Of(table, new() { ["Id"] = "unique", ["When"] = "required; date", ["Tags"] = "required", ["Name"] = "length 3", ["Double"] = "integer", ["ValidationErrors"] = "optional" },
            step => step.ThrowOnInvalid = false);

        foreach (var result in new[] { run.ValidRows, run.ErrorRows })
        {
            Assert.Equal(("Orders", "de-DE", true), (result.TableName, result.Locale.Name, result.CaseSensitive));
            Assert.Equal(table.Columns.Cast<DataColumn>().Select(column => (column.ColumnName, column.Caption, column.DataType, column.DateTimeMode)),
                result.Columns.Cast<DataColumn>().Take(6).Select(column => (column.ColumnName, column.Caption, column.DataType, column.DateTimeMode)));
            Assert.Empty(result.Constraints);
            Assert.All(result.Columns.Cast<DataColumn>(), column => Assert.False(column.ReadOnly || column.AutoIncrement || column.MaxLength > 0 || column.Expression != ""));
        }
        var row = Assert.Single(run.ValidRows.Rows.Cast<DataRow>());
        Assert.Equal([5, when, tags, "abc", 10, "theirs"], row.ItemArray);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)row["When"]).Kind);
        Assert.Same(tags, row["Tags"]);
        row = Assert.Single(run.ErrorRows.Rows.Cast<DataRow>());
        Assert.Equal([6, DBNull.Value, DBNull.Value, DBNull.Value, 12, DBNull.Value,
            "\"When\" [required] The value is missing. \"Tags\" [required] The value is missing."], row.ItemArray);
        Assert.Equal("ValidationErrors2", run.ErrorRows.Columns[6].ColumnName);

        // The input is untouched.
        Assert.All(table.Rows.Cast<DataRow>(), original => Assert.Equal(DataRowState.Unchanged, original.RowState));
        Assert.Equal(6, table.Columns.Count);
        Assert.Equal([id], table.PrimaryKey);
    }

    [Fact]
    public void ADeletedRowIsLeftOutButKeepsItsNumber()
    {
        var table = Table(["Id"], ["1"], ["x"], ["y"]);
        table.AcceptChanges();
        table.Rows[1].Delete();
        var run = ValidationRun.Of(table, new() { ["Id"] = "integer; unique" }, step => step.ThrowOnInvalid = false);
        Assert.Equal(["3 Id integer"], run.Failed);
        Assert.Equal(["1"], Rows(run.ValidRows));
        Assert.Single(run.ErrorRows.Rows);
    }

    [Fact]
    public void AColumnNameIsMatchedExactlyBeforeItsCaseIsIgnored()
    {
        var table = Table(["id", "ID", "Name"], ["1", "x", "a"]);
        Assert.Null(ValidationRun.Of(table, new() { ["id"] = "integer", ["ID"] = "regex x", ["NAME"] = "required" }).Failure);
        // Neither of the two is the obvious choice for this name.
        Assert.Equal(["Id missing", "ID extra"], ValidationRun.Of(table, new() { ["Id"] = "integer", ["id"] = "integer", ["Name"] = "required" }).Failed);
    }

    [Fact]
    public void RejectedValuesAreWrittenOnlyOnRequest()
    {
        var table = Table(["Iban", "Line"], ["private-1", 1], ["private-1", 1]);
        Dictionary<string, InArgument<string>> Rules() => new() { ["Iban"] = "iban; unique k", ["Line"] = "unique k" };
        var run = ValidationRun.Of(table, Rules());
        Assert.DoesNotContain("private", run.Failure!.ToString());
        Assert.All(run.Errors, error => Assert.DoesNotContain("private", error.ToString()));
        Assert.All(run.ErrorRows.Rows.Cast<DataRow>(), row => Assert.DoesNotContain("private", (string)row["ValidationErrors"]));

        run = ValidationRun.Of(table, Rules(), step => step.IncludeRejectedValues = true);
        Assert.Equal([
            "Row 1 \"Iban\" [iban] The value must be an IBAN that starts with a registered country code. Value: \"private-1\".",
            "Row 1 \"Iban\" [unique] The combination of \"Iban\", \"Line\" is also in row 2. Value: \"private-1\", 1."], run.Errors.Take(2).Select(error => error.ToString()));
        Assert.Contains("Value: \"private-1\", 1.", run.Failure!.Message);
    }

    // The first row of a file without a header becomes the names of its columns.
    [Fact]
    public void TheNamesOfExtraColumnsAreWrittenOnlyOnRequest()
    {
        var table = Table(["1001", "Private Name"], ["1002", "x"], ["1003", "y"]);
        Dictionary<string, InArgument<string>> Rules() => new() { ["OrderId"] = "required" };
        var run = ValidationRun.Of(table, Rules());
        string[] problems = ["\"OrderId\" [missing] The column is missing.", "[extra] Column 1 is not listed in Rules.", "[extra] Column 2 is not listed in Rules."];
        Assert.Equal(["Validate Data Table found 3 problems.", .. problems], run.Failure!.Message.Split(Environment.NewLine));
        Assert.Equal(["OrderId", "1001", "Private Name"], run.Errors.Select(error => error.Field));
        var reasons = run.ErrorRows.Rows.Cast<DataRow>().Select(row => row["ValidationErrors"]).ToArray();
        Assert.Equal(string.Join(" ", problems), reasons[0]);
        // A long table would otherwise hold the same text many thousand times.
        Assert.Same(reasons[0], reasons[1]);

        run = ValidationRun.Of(table, Rules(), step => step.IncludeRejectedValues = true);
        Assert.Contains("[extra] Column 2 is not listed in Rules. Value: \"Private Name\".", run.Failure!.Message);
    }

    // The message reaches a log entry and a queue item. A long file must not flood them.
    [Fact]
    public void TheExceptionListsTheFirstFiftyProblems()
    {
        var run = ValidationRun.Of(Table(["Id"], [.. Enumerable.Range(1, 60).Select(_ => new object?[] { "x" })]), new() { ["Id"] = "integer" });
        var lines = run.Failure!.Message.Split(Environment.NewLine);
        Assert.Equal(["Validate Data Table found 60 problems.", "Row 1 \"Id\" [integer] The value must be a whole number."], lines[..2]);
        Assert.Equal(["Row 50 \"Id\" [integer] The value must be a whole number.", "Errors lists 10 more."], lines[^2..]);
        Assert.Equal(60, run.Errors.Length);
        Assert.Equal("Validate Data Table found 1 problem.", ValidationRun.Of(Table(["Id"], ["x"]), new() { ["Id"] = "integer" }).Failure!.Message.Split(Environment.NewLine)[0]);
    }

    [Fact]
    public void ColumnNamesCannotAddLinesToTheReport()
    {
        var run = ValidationRun.Of(Table(["Id\r\nforged"], ["x"]), new() { ["Id\r\nforged"] = "integer" });
        Assert.Equal(["Validate Data Table found 1 problem.", "Row 1 \"Id  forged\" [integer] The value must be a whole number."], run.Failure!.Message.Split(Environment.NewLine));
    }

    // A column can have the name of a property of the activity.
    [Fact]
    public void ColumnsCanBeNamedLikeTheSettings()
    {
        var table = Table(["Culture", "Rules", "DataTable", "Errors"], ["1,5", 1, 1, "x"]);
        var run = ValidationRun.Of(table, new() { ["Culture"] = "number 1.5", ["Rules"] = "required", ["DataTable"] = "required", ["Errors"] = "integer" }, step => step.Culture = "de-DE");
        Assert.Equal(["1 Errors integer"], run.Failed);
    }

    [Fact]
    public void AMissingTableIsADefectOfTheWorkflow()
    {
        Assert.IsType<ArgumentNullException>(ValidationRun.Of((DataTable)null!, new() { ["Id"] = "required" }).Failure);
        var step = new ValidateDataTable { DataTable = null!, Rules = new() { ["Id"] = "unique; length" } };
        var result = ActivityValidationServices.Validate(new Sequence { Activities = { step } });
        Assert.Equal(["\"Id\": length needs a number of characters such as 1..50, ..50 or 10.", "Value for a required activity argument 'DataTable' was not supplied."],
            result.Errors.Select(error => error.Message).Order());
    }

    private static DataTable Table(string[] columns, params object?[][] rows)
    {
        var table = new DataTable();
        foreach (var column in columns) table.Columns.Add(column, typeof(object));
        foreach (var row in rows) table.Rows.Add(row);
        return table;
    }

    private static string[] Rows(DataTable table) => [.. table.Rows.Cast<DataRow>().Select(row => string.Join('|', row.ItemArray))];
}

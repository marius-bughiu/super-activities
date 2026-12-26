using System.Activities;
using System.Data;
using System.Globalization;
using System.Text;
using Xunit;

namespace Super.Data.Activities.Tests;

public sealed class CsvTests : Folder
{
    private long ToParquet(string csv, Dictionary<string, string>? types = null, char delimiter = ',', bool header = true, string? culture = null, string? encoding = null)
    {
        File.WriteAllText(At("a.csv"), csv, encoding is null ? new UTF8Encoding(false) : CodePagesEncodingProvider.Instance.GetEncoding(encoding)!);
        return CsvConversion.ToParquet(At("a.csv"), At("a.parquet"), new(delimiter, header, encoding, culture is null ? null : CultureInfo.GetCultureInfo(culture)), types, default, 1000, default);
    }

    private DataTable Parquet()
    {
        using var source = new ParquetSource(At("a.parquet"));
        return source.ReadAll(1_000_000, default);
    }

    private string ToCsv(char delimiter = ',', bool header = true, params string[] columns)
    {
        CsvConversion.FromParquet(At("a.parquet"), At("b.csv"), new(delimiter, header), columns, default);
        return File.ReadAllText(At("b.csv"));
    }

    [Fact]
    public void TextAndNullsSurviveBothDirections()
    {
        const string csv = "Id,Name,Note\r\n007,\"Müller, \"\"A\"\"\",\"line 1\nline 2\"\r\n1.10,,\"\"\r\n1E5,\" x \",日本\r\n";
        Assert.Equal(3, ToParquet(csv));
        var table = Parquet();
        Assert.All(table.Columns.Cast<DataColumn>(), column => Assert.Equal(typeof(string), column.DataType));
        Assert.Equal(["007", "Müller, \"A\"", "line 1\nline 2"], table.Rows[0].ItemArray);
        // Nothing between the delimiters is null, quotes are an empty text.
        Assert.Equal(["1.10", DBNull.Value, ""], table.Rows[1].ItemArray);
        Assert.Equal(csv, ToCsv());
    }

    [Fact]
    public void AnEmptyFieldInQuotesIsAValueOnlyInATextOrBinaryColumn()
    {
        var types = new Dictionary<string, string> { ["Data"] = "binary", ["Count"] = "int32", ["Amount"] = "decimal(10,2)", ["Day"] = "date", ["On"] = "boolean" };
        // Many programs put quotes around every field.
        ToParquet("\"Name\",\"Data\",\"Count\",\"Amount\",\"Day\",\"On\"\n\"\",\"\",\"\",\"\",\"\",\"\"\n,,,,,\n", types);
        var table = Parquet();
        Assert.Equal(["", Array.Empty<byte>(), DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value], table.Rows[0].ItemArray);
        Assert.All(table.Rows[1].ItemArray, value => Assert.Equal(DBNull.Value, value));
        // A space is not empty.
        Assert.Contains("is not a valid int32", Assert.Throws<FormatException>(() => ToParquet("A,B\n1,\" \"\n", Make.Types("B", "int32"))).Message);
    }

    [Fact]
    public void EveryTypeSurvivesBothDirections()
    {
        var table = Make.EveryType();
        // Ticks have their own text form in a CSV file, and a char needs one character.
        table.Columns.Remove("Letter");
        TableWriter.ToParquet(At("a.parquet"), table, null, default, 10, default);
        Dictionary<string, string> types;
        using (var source = new ParquetSource(At("a.parquet")))
        {
            types = source.Fields.ToDictionary(field => field.Name, field => field.Type.ToString());
            table = source.ReadAll(10, default);
        }
        string csv = ToCsv(';');
        ToParquet(csv, types, ';');
        Same.Tables(table, Parquet());
        Assert.Equal(csv, ToCsv(';'));
    }

    [Fact]
    public void NumbersAndDatesFollowTheCulture()
    {
        var types = new Dictionary<string, string> { ["Amount"] = "decimal(10,2)", ["Day"] = "date", ["Count"] = "int32", ["Rate"] = "double" };
        ToParquet("Amount;Day;Count;Rate\n1.234,50;31.12.2024;1.000;0,1\n", types, ';', culture: "de-DE");
        Assert.Equal([1234.50m, new DateOnly(2024, 12, 31), 1000, 0.1], Parquet().Rows[0].ItemArray);
        Assert.Equal("Amount,Day,Count,Rate\r\n1234.50,2024-12-31,1000,0.1\r\n", ToCsv());
        // .NET itself would read 1.5 as 15 here.
        Assert.Contains("column 'Rate' that is not a valid double", Assert.Throws<FormatException>(() => ToParquet("Amount;Day;Count;Rate\n1;31.12.2024;1;1.5\n", types, ';', culture: "de-DE")).Message);
    }

    [Theory]
    [InlineData("de-DE", "1.5.2024", "2024-05-01T00:00:00")]
    [InlineData("de-DE", "01.05.2024 9:30", "2024-05-01T09:30:00")]
    [InlineData("de-DE", "1. Mai 2024 09:30:15.25", "2024-05-01T09:30:15.25")]
    [InlineData("de-DE", "2024-05-01", "2024-05-01T00:00:00")]
    [InlineData("en-US", "5/1/2024", "2024-05-01T00:00:00")]
    [InlineData("en-US", "5/1/2024 9:30 PM", "2024-05-01T21:30:00")]
    [InlineData("en-US", "5/1/2024 21:30:15", "2024-05-01T21:30:15")]
    [InlineData("en-US", "May 1, 2024", "2024-05-01T00:00:00")]
    [InlineData("en-GB", "1/5/2024", "2024-05-01T00:00:00")]
    public void CompleteDatesFollowTheCulture(string culture, string text, string expected)
    {
        ToParquet($"When;\"x\"\n{text};\n", Make.Types("When", "timestamp(us)"), ';', culture: culture);
        Assert.Equal(expected, TextValue.Format(Parquet().Rows[0][0]));
    }

    // .NET takes missing parts from today, so the same file would give another result tomorrow.
    [Theory]
    [InlineData("de-DE", "1.5")]
    [InlineData("de-DE", "1,5")]
    [InlineData("de-DE", "12.2026")]
    [InlineData("de-DE", "Mai 2026")]
    [InlineData("de-DE", "31.12.24")]
    [InlineData("de-DE", "31.12.2024 25:00")]
    [InlineData("de-DE", "30.2.2024")]
    [InlineData("de-DE", "10:30")]
    [InlineData("en-US", "1.5")]
    [InlineData("en-US", "3/4")]
    [InlineData("en-US", "0:00")]
    [InlineData("en-US", "10:30 PM")]
    [InlineData("en-US", "31/12/2024")]
    [InlineData("en-US", "12")]
    [InlineData("en-US", "Monday")]
    public void IncompleteDatesAreNotCompleted(string culture, string text)
    {
        foreach (var type in new[] { "date", "timestamp(us)" })
            Assert.Contains($"is not a valid {type}", Assert.Throws<FormatException>(() => ToParquet($"When;\"x\"\n\"{text}\";\n", Make.Types("When", type), ';', culture: culture)).Message);
    }

    // Whatever the data of a culture says, a date is read as it was written or not at all.
    [Fact]
    public void NoCultureChangesADate()
    {
        var date = new DateTime(2024, 5, 3);
        int read = 0;
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            if (!CultureDate.TryParse(date.ToString("d", culture), culture, out var value)) continue;
            Assert.Equal((culture.Name, date), (culture.Name, value));
            read++;
        }
        Assert.InRange(read, 100, int.MaxValue);
    }

    [Theory]
    [InlineData("int32", "1.5", "has a fraction")]
    [InlineData("int32", "1,000", "is not a valid int32")]
    [InlineData("int32", "abc", "is not a valid int32")]
    [InlineData("int8", "200", "outside the range of int8")]
    [InlineData("decimal(5,2)", "1.005", "more decimal places")]
    [InlineData("double", "0.12345678901234567890", "more digits than double can keep")]
    [InlineData("date", "31.12.2024", "is not a valid date")]
    [InlineData("date", "2024-12-31T10:00", "a time of day that date cannot keep")]
    [InlineData("timestamp(us)", "2024-12-31T10:00:00Z", "a time zone that timestamp(us) cannot keep")]
    [InlineData("timestamp(us)", "2024-12-31T10:00:00.1234567", "a more precise time")]
    [InlineData("timestamp_utc(us)", "2024-12-31T10:00:00", "needs Z or an offset")]
    [InlineData("boolean", "yes", "is not a valid boolean")]
    [InlineData("uuid", "x", "is not a valid uuid")]
    public void AValueThatDoesNotFitStopsTheConversion(string type, string text, string problem)
    {
        var error = Assert.Throws<FormatException>(() => ToParquet($"Key,Value\nx,\ny,\"{text}\"\n", Make.Types("Value", type)));
        Assert.StartsWith("Line 3: the CSV file ", error.Message);
        Assert.Contains(problem, error.Message);
        Assert.Contains("'Value'", error.Message);
        Assert.DoesNotContain(text, error.Message);
        Assert.Equal(["a.csv"], Names);
    }

    [Theory]
    [InlineData("", "The CSV file is empty")]
    [InlineData("A,B\n1\n", "Line 2: the CSV file has 1 fields instead of 2")]
    [InlineData("A,B\n1,\"2\n3,4\n", "Line 2: the CSV file has a quote without an end")]
    [InlineData("A,B\n1,\"2\"x\n", "Line 2: the CSV file has text behind the closing quote")]
    [InlineData("A,B\n\"1\n2\",3\n1,2\"\n", "Line 4: the CSV file has a quote inside a field without quotes")]
    [InlineData("A,\n1,2\n", "no name for column 2")]
    [InlineData("A,A\n1,2\n", "same name")]
    public void DamagedCsvNamesTheLine(string csv, string problem)
    {
        var error = Assert.ThrowsAny<Exception>(() => ToParquet(csv));
        Assert.True(error is FormatException or ArgumentException, error.ToString());
        Assert.Contains(problem, error.Message);
    }

    [Fact]
    public void EmptyLinesAndTheLastLineEnd()
    {
        Assert.Equal(2, ToParquet("A,B\n1,2\n\n\r\n3,4"));
        Assert.Equal(["1", "3"], Parquet().Rows.Cast<DataRow>().Select(row => row[0]));
        // In a file with one column an empty line is a missing value.
        Assert.Equal(3, ToParquet("A\n1\n\n3\n"));
        Assert.Equal("A\r\n1\r\n\r\n3\r\n", ToCsv());
        Assert.Equal(0, ToParquet("A,B\n"));
        Assert.Equal("A,B\r\n", ToCsv());
        Assert.Equal(1, ToParquet("1\t2", delimiter: '\t', header: false));
        Assert.Equal("2\r\n", ToCsv(',', false, "Column2"));
    }

    [Fact]
    public void EncodingsAreExplicit()
    {
        ToParquet("Name\nMüller\n", encoding: "windows-1252");
        Assert.Equal("Müller", Parquet().Rows[0][0]);
        File.WriteAllBytes(At("a.csv"), [.. "Name\nM"u8, 0xFC, .. "ller\n"u8]);
        var options = new CsvOptions(',', true);
        Assert.Contains("do not match its encoding", Assert.Throws<FormatException>(() => CsvConversion.ToParquet(At("a.csv"), At("b.parquet"), options, null, default, 10, default)).Message);
        Assert.Contains("encoding 'nope' is not known", Assert.Throws<ArgumentException>(() => CsvReader.Open(At("a.csv"), "nope")).Message);
        File.WriteAllText(At("a.csv"), "Name\nMüller\n", Encoding.Unicode);
        CsvConversion.ToParquet(At("a.csv"), At("a.parquet"), options, null, default, 10, default);
        Assert.Equal("Müller", Parquet().Rows[0][0]);
        // Excel writes a byte order mark. It must not turn wrong bytes into replacement characters.
        foreach (var content in new byte[][] { [0xEF, 0xBB, 0xBF, .. "Name\nM"u8, 0xFC, .. "ller\n"u8], [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Name\n"), 0, 0xD8, 0x41, 0] })
        {
            File.WriteAllBytes(At("a.csv"), content);
            Assert.Contains("do not match its encoding", Assert.Throws<FormatException>(() => CsvConversion.ToParquet(At("a.csv"), At("b.parquet"), options, null, default, 10, default)).Message);
        }
    }

    // A row can hold many megabytes. The writer must not wait for a number of rows.
    [Fact]
    public void LargeValuesEndARowGroupEarly()
    {
        using (var file = File.Create(At("a.parquet")))
        {
            var writer = new ParquetWriter(file, [new("Data", new(ColumnKind.Binary), false)], ParquetCompression.Snappy, 100_000, groupBytes: 1 << 20);
            for (int i = 1; i <= 20; i++)
            {
                var value = new byte[300_000];
                new Random(i).NextBytes(value);
                writer.Add([value]);
                // At most four rows of 300 KB wait for the end of their row group.
                Assert.InRange(file.Length, (i - 3) * 300_000L, (i + 1) * 300_000L);
            }
            writer.Finish();
        }
        using var source = new ParquetSource(At("a.parquet"));
        Assert.Equal([4, 4, 4, 4, 4], source.Metadata.Groups.Select(group => group.Rows));
        Assert.Equal(20, source.ReadAll(100, default).Rows.Count);
    }

    [Fact]
    public void AFailedConversionKeepsTheOldFile()
    {
        File.WriteAllText(At("a.parquet"), "old");
        Assert.Throws<FormatException>(() => ToParquet("A\n1\nx\n", Make.Types("A", "int32")));
        Assert.Equal("old", File.ReadAllText(At("a.parquet")));
        Assert.Equal(["a.csv", "a.parquet"], Names);
        Assert.Contains("must be different", Assert.Throws<ArgumentException>(() => CsvConversion.ToParquet(At("a.csv"), At("A.CSV"), new(',', true), null, default, 10, default)).Message);
        Assert.Contains("must be different", Assert.Throws<ArgumentException>(() => CsvConversion.FromParquet(At("a.csv"), At("a.csv"), new(',', true), null, default)).Message);
    }

    [Fact]
    public void TheActivitiesConvertInBothDirections()
    {
        File.WriteAllText(At("in.csv"), "Id\tAmount\n1\t2.50\n");
        var there = WorkflowInvoker.Invoke(new ConvertCsvToParquet
        {
            SourceFile = At("in.csv"),
            TargetFile = At("x.parquet"),
            Delimiter = "\\t",
            ColumnTypes = new InArgument<Dictionary<string, string>>(_ => Make.Types("Amount", "decimal(18,2)")),
            Compression = ParquetCompression.Zstandard
        });
        Assert.Equal(1L, there["RowCount"]);
        var back = WorkflowInvoker.Invoke(new ConvertParquetToCsv { SourceFile = At("x.parquet"), TargetFile = At("out.csv"), Delimiter = "|" });
        Assert.Equal(1L, back["RowCount"]);
        Assert.Equal("Id|Amount\r\n1|2.50\r\n", File.ReadAllText(At("out.csv")));
        foreach (var wrong in new[] { "ab", "\"", "\n" })
            Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(new ConvertParquetToCsv { SourceFile = At("x.parquet"), TargetFile = At("out.csv"), Delimiter = wrong }));
        Assert.Contains("culture 'xx-nope'", Assert.Throws<ArgumentException>(() => WorkflowInvoker.Invoke(
            new ConvertCsvToParquet { SourceFile = At("in.csv"), TargetFile = At("x.parquet"), Culture = "xx-nope" })).Message);
    }
}

using System.Data;
using Xunit;

namespace Super.Data.Activities.Tests;

public sealed class RoundTripTests : Folder
{
    private DataTable Parquet(DataTable table, Dictionary<string, string>? types = null, ParquetCompression compression = default, int group = 100_000, string[]? text = null)
    {
        Assert.Equal(table.Rows.Count, TableWriter.ToParquet(At("a.parquet"), table, types, compression, group, default));
        using var source = new ParquetSource(At("a.parquet"), null, text);
        return source.ReadAll(1_000_000, default);
    }

    private DataTable Avro(DataTable table, Dictionary<string, string>? types = null, AvroCompression compression = default, string? schema = null, string[]? text = null)
    {
        Assert.Equal(table.Rows.Count, TableWriter.ToAvro(At("a.avro"), table, schema, types, compression, default));
        using var source = new AvroSource(At("a.avro"), null, text);
        return source.ReadAll(1_000_000, default);
    }

    [Theory]
    [InlineData(ParquetCompression.Snappy)]
    [InlineData(ParquetCompression.Zstandard)]
    [InlineData(ParquetCompression.Gzip)]
    [InlineData(ParquetCompression.None)]
    public void ParquetKeepsEveryTypeAndNull(ParquetCompression compression)
    {
        var table = Make.EveryType();
        Same.Tables(table, Parquet(table, compression: compression));
    }

    [Theory]
    [InlineData(AvroCompression.Deflate)]
    [InlineData(AvroCompression.Snappy)]
    [InlineData(AvroCompression.Zstandard)]
    [InlineData(AvroCompression.None)]
    public void AvroKeepsEveryTypeAndNull(AvroCompression compression)
    {
        var table = Make.EveryType(wholeMicroseconds: true);
        Same.Tables(table, Avro(table, compression: compression));
    }

    [Fact]
    public void ManyRowsCrossPagesGroupsAndBlocks()
    {
        var table = new DataTable { Columns = { { "Id", typeof(int) }, { "Name", typeof(string) }, { "Flag", typeof(bool) }, { "Rare", typeof(double) } } };
        table.Columns["Id"]!.AllowDBNull = false;
        var random = new Random(7);
        for (int i = 0; i < 65_000; i++)
            table.Rows.Add(i, i % 7 == 0 ? null : new string('x', random.Next(60)) + i, i % 3 == 0 ? null : random.Next(2) == 1, i is > 30_000 and < 30_005 ? i / 4.0 : null);
        Same.Tables(table, Parquet(table, group: 25_000));
        Same.Tables(table, Avro(table));
        using var file = new ParquetSource(At("a.parquet"));
        Assert.Equal([25_000, 25_000, 15_000], file.Metadata.Groups.Select(group => group.Rows));
    }

    [Fact]
    public void AnEmptyTableKeepsItsColumns()
    {
        var table = Make.EveryType(wholeMicroseconds: true).Clone();
        Same.Tables(table, Parquet(table));
        Same.Tables(table, Avro(table));
    }

    [Fact]
    public void ColumnsWithoutNullStayRequired()
    {
        var table = Make.Column<string>("Name", "a", "b");
        table.Columns[0].AllowDBNull = false;
        Same.Tables(table, Parquet(table));
        Same.Tables(table, Avro(table));
        using var file = new ParquetSource(At("a.parquet"));
        Assert.Equal(0, file.Metadata.Leaves[0].Repetition);
    }

    [Fact]
    public void DeletedRowsAreNotWritten()
    {
        var table = Make.Column<int>("Id", 1, 2, 3);
        table.AcceptChanges();
        table.Rows[1].Delete();
        TableWriter.ToParquet(At("b.parquet"), table, null, default, 10, default);
        using var source = new ParquetSource(At("b.parquet"));
        Assert.Equal([1, 3], source.ReadAll(10, default).Rows.Cast<DataRow>().Select(row => (int)row[0]));
    }

    [Fact]
    public void ColumnsOfTypeObjectUseTheTypeOfTheirValues()
    {
        var table = Make.Column<object>("Amount", 1.5, null, 2.0);
        var result = Parquet(table);
        Assert.Equal(typeof(double), result.Columns[0].DataType);
        Assert.Equal(1.5, result.Rows[0][0]);
        Assert.Equal(typeof(string), Parquet(Make.Column<object>("Empty", null, null)).Columns[0].DataType);
        var mixed = Assert.Throws<ArgumentException>(() => Parquet(Make.Column<object>("Amount", 1.5, "x")));
        Assert.Contains("several types, such as Double and String", mixed.Message);
        // A named type settles it.
        Assert.Equal(["1.5", "x"], Parquet(Make.Column<object>("Amount", 1.5, "x"), Make.Types("Amount", "string")).Rows.Cast<DataRow>().Select(row => (string)row[0]));
    }

    [Theory]
    [InlineData("int64", "42", 42L)]
    [InlineData("double", "1.5", 1.5)]
    [InlineData("boolean", "true", true)]
    [InlineData("string", " 007 ", " 007 ")]
    public void TextBecomesANamedType(string type, string text, object expected)
    {
        Assert.Equal(expected, Parquet(Make.Column<string>("A", text), Make.Types("A", type)).Rows[0][0]);
        Assert.Equal(expected, Avro(Make.Column<string>("A", text), Make.Types("A", type)).Rows[0][0]);
    }

    [Theory]
    [InlineData("decimal(4,2)", 12.345, "more decimal places than decimal(4,2)")]
    [InlineData("decimal(4,2)", 123.0, "outside the range of decimal(4,2)")]
    [InlineData("int32", 1.5, "a fraction that int32 cannot keep")]
    [InlineData("int8", 128.0, "outside the range of int8")]
    [InlineData("uint8", -1.0, "outside the range of uint8")]
    [InlineData("float", 0.1234567890123, "more digits than float can keep")]
    [InlineData("int64", double.NaN, "has a fraction that int64 cannot keep")]
    [InlineData("boolean", 1.0, "is a Double, which does not convert to boolean")]
    public void AValueThatDoesNotFitNamesItsPlaceAndNotItself(string type, double value, string problem)
    {
        var table = Make.Column<double>("Amount", 1.0, value);
        if (type == "boolean") table = Make.Column<double>("Amount", value, value);
        foreach (var write in new Action[] { () => Parquet(table, Make.Types("Amount", type)), () => Avro(table, Make.Types("Amount", type)) })
        {
            var error = Assert.Throws<ArgumentException>(write);
            Assert.Contains(problem, error.Message);
            Assert.StartsWith(type == "boolean" ? "Row 1, column 'Amount'" : "Row 2, column 'Amount'", error.Message);
            Assert.DoesNotContain("0.1234", error.Message);
            Assert.DoesNotContain("12.345", error.Message);
        }
        Assert.Empty(Names);
    }

    [Fact]
    public void TimesAreNeverCut()
    {
        var precise = new DateTime(2024, 1, 1).AddTicks(1);
        foreach (var type in new[] { "timestamp(us)", "timestamp(ms)", "date" })
            Assert.Contains("keep", Assert.Throws<ArgumentException>(() => Parquet(Make.Column<DateTime>("At", precise), Make.Types("At", type))).Message);
        // 100 ns steps need nanoseconds, which end in 2262.
        Assert.Contains("the years 1677 to 2262", Assert.Throws<ArgumentException>(() => Parquet(Make.Column<DateTime>("At", DateTime.MaxValue))).Message);
        Same.Tables(Make.Column<DateTime>("At", new DateTime(9999, 12, 31), DateTime.MinValue), Parquet(Make.Column<DateTime>("At", new DateTime(9999, 12, 31), DateTime.MinValue)));
        var rounded = Parquet(Make.Column<DateTime>("At", new DateTime(2024, 5, 6)), Make.Types("At", "date"));
        Assert.Equal(new DateOnly(2024, 5, 6), rounded.Rows[0][0]);
        Assert.Contains("Avro keeps microseconds", Assert.Throws<ArgumentException>(() => Avro(Make.Column<TimeOnly>("At", new TimeOnly(1)))).Message);
    }

    [Fact]
    public void TimeZonesAreNeverDroppedSilently()
    {
        var offset = Make.Column<DateTimeOffset>("At", new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.FromHours(2)));
        Assert.Contains("time zone offsets", Assert.Throws<ArgumentException>(() => Parquet(offset)).Message);
        Assert.Equal(new DateTimeOffset(2024, 1, 1, 10, 0, 0, TimeSpan.Zero), Parquet(offset, Make.Types("At", "timestamp_utc")).Rows[0][0]);
        Assert.Equal("2024-01-01T12:00:00+02:00", Parquet(offset, Make.Types("At", "string")).Rows[0][0]);
        var mixed = Make.Column<object>("At", new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2024, 1, 1));
        Assert.Contains("mixes UTC and other", Assert.Throws<ArgumentException>(() => Avro(mixed)).Message);
        Assert.Contains("without a time zone", Assert.Throws<ArgumentException>(() => Avro(mixed, Make.Types("At", "timestamp_utc"))).Message);
    }

    [Theory]
    [InlineData("79228162514264337593543950335", 0)]
    [InlineData("0.0000000000000000000000000001", 28)]
    [InlineData("-1.10", 2)]
    public void DecimalsKeepAllDigits(string text, int scale)
    {
        decimal value = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var result in new[] { Parquet(Make.Column<decimal>("A", value)), Avro(Make.Column<decimal>("A", value)) })
        {
            Assert.Equal(value, result.Rows[0][0]);
            Assert.Equal(scale, decimal.GetBits((decimal)result.Rows[0][0])[3] >> 16 & 255);
        }
    }

    [Fact]
    public void ADecimalFindsItsDouble()
    {
        // Convert.ToDouble returns a neighbor for about one of ten such decimals.
        var random = new Random(9);
        double[] numbers = [.. Enumerable.Range(0, 1000).Select(_ => 0.001 + random.NextDouble() * 1000)];
        object?[] decimals = [.. numbers.Select(number => (object?)decimal.Parse(TextValue.Format(number), System.Globalization.CultureInfo.InvariantCulture))];
        foreach (var result in new[] { Parquet(Make.Column<decimal>("A", decimals), Make.Types("A", "double")), Avro(Make.Column<decimal>("A", decimals), Make.Types("A", "double")) })
            Assert.Equal(numbers, result.Rows.Cast<DataRow>().Select(row => (double)row[0]));
        Assert.Contains("more digits than double can keep",
            Assert.Throws<ArgumentException>(() => Parquet(Make.Column<decimal>("A", 0.12345678901234567891m), Make.Types("A", "double"))).Message);
    }

    [Fact]
    public void ALastDigitIsNeverDropped()
    {
        const string digits = "8.0000000000000000000000000001";
        var table = Make.Column<string>("A", digits);
        var types = Make.Types("A", "decimal(29,28)");
        foreach (var read in new Func<string[], DataTable>[] { text => Parquet(table, types, text: text), text => Avro(table, types, text: text) })
        {
            Assert.Contains("Row 1: the file has a value in column 'A' that is outside the range of a .NET decimal", Assert.Throws<InvalidDataException>(() => read([])).Message);
            Assert.Equal(digits, read(["A"]).Rows[0][0]);
        }
    }

    [Fact]
    public void DecimalsThatNeedMoreThan38DigitsFail() => Assert.Contains("needs 29 digits before and 28 after",
        Assert.Throws<ArgumentException>(() => Parquet(Make.Column<decimal>("A", decimal.MaxValue, 0.0000000000000000000000000001m))).Message);

    [Fact]
    public void ALargeDecimalIsReadAsText()
    {
        const string digits = "12345678901234567890123456789012345.678";
        var table = Make.Column<string>("A", digits);
        foreach (var (read, asText) in new (Func<DataTable>, Func<DataTable>)[]
        {
            (() => Parquet(table, Make.Types("A", "decimal(38,3)")), () => Parquet(table, Make.Types("A", "decimal(38,3)"), text: ["A"])),
            (() => Avro(table, Make.Types("A", "decimal(38,3)")), () => Avro(table, Make.Types("A", "decimal(38,3)"), text: ["A"]))
        })
        {
            var error = Assert.Throws<InvalidDataException>(read);
            Assert.StartsWith("Row 1: the file has a value in column 'A' that is outside the range of a .NET decimal", error.Message);
            Assert.DoesNotContain("1234", error.Message);
            Assert.Equal(digits, asText().Rows[0][0]);
        }
    }

    [Fact]
    public void TheSchemaOfAnAvroFileDecidesTheTypes()
    {
        const string schema = """
            {"type":"record","name":"Order","namespace":"example.sales","fields":[
              {"name":"Amount","type":{"type":"bytes","logicalType":"decimal","precision":10,"scale":2}},
              {"name":"Id","type":"long"},
              {"name":"Status","type":{"type":"enum","name":"State","symbols":["Open","Closed"]},"default":"Open"},
              {"name":"Note","type":["null","string"],"default":null},
              {"name":"Lines","type":{"type":"array","items":{"type":"record","name":"Line","fields":[
                {"name":"Sku","type":"string"},{"name":"Price","type":{"type":"fixed","name":"Money","size":8,"logicalType":"decimal","precision":12,"scale":3}},
                {"name":"Tags","type":{"type":"map","values":["null","int","string"]},"default":{}}]}}}]}
            """;
        var table = new DataTable { Columns = { { "Id", typeof(int) }, { "Amount", typeof(double) }, { "Lines", typeof(string) } } };
        table.Rows.Add(1, 12.5, """[{"Sku":"A","Price":-0.125},{"Sku":"B","Price":"7.5","Tags":{"x":1,"y":"z","n":null}}]""");
        var result = Avro(table, schema: schema);
        Assert.Equal(["Amount", "Id", "Status", "Note", "Lines"], result.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
        Assert.Equal([12.50m, 1L, "Open", DBNull.Value, """[{"Sku":"A","Price":-0.125,"Tags":{}},{"Sku":"B","Price":7.500,"Tags":{"x":1,"y":"z","n":null}}]"""], result.Rows[0].ItemArray);
        // What Read Avro returns can be written again.
        Same.Tables(result, Avro(result, schema: schema));

        void Fails(string problem, Action<DataTable> change)
        {
            var copy = table.Copy();
            change(copy);
            Assert.Contains(problem, Assert.Throws<ArgumentException>(() => Avro(copy, schema: schema)).Message);
        }
        Fails("no field for the column 'Extra'", copy => copy.Columns.Add("Extra"));
        Fails("The field 'Id' of the Avro schema has no column", copy => copy.Columns.Remove("Id"));
        Fails("does not allow null", copy => copy.Rows[0]["Id"] = DBNull.Value);
        Fails("more decimal places than decimal(10,2)", copy => copy.Rows[0]["Amount"] = 0.001);
        Fails("not valid JSON text", copy => copy.Rows[0]["Lines"] = "x");
        Fails("no JSON array", copy => copy.Rows[0]["Lines"] = "{}");
        Fails("a property that the schema does not name", copy => copy.Rows[0]["Lines"] = """[{"Sku":"A","Price":1,"Other":1}]""");
        Fails("a JSON value that is not a string", copy => copy.Rows[0]["Lines"] = """[{"Sku":1,"Price":1}]""");
        Fails("symbol of the enum", copy => { copy.Columns.Add("Status"); copy.Rows[0]["Status"] = "Lost"; });
    }

    [Fact]
    public void OnlyNamesOfTypesCanHaveANamespace()
    {
        static string Schema(string field) => $$"""{"type":"record","name":"sales.Order","fields":[{"name":"{{field}}","type":"int"}]}""";
        Avro(Make.Column<int>("OrderId", 1), schema: Schema("OrderId"));
        var old = File.ReadAllBytes(At("a.avro"));
        // Other readers reject this name.
        Assert.Contains("a field without a valid name", Assert.Throws<ArgumentException>(() =>
            Avro(Make.Column<int>("Order.Id", 1), schema: Schema("Order.Id"))).Message);
        Assert.Equal(old, File.ReadAllBytes(At("a.avro")));
    }

    [Theory]
    [InlineData("Order Id", "Avro does not allow the column name")]
    [InlineData("1st", "Avro does not allow the column name")]
    public void AvroNamesHaveRules(string name, string problem) =>
        Assert.Contains(problem, Assert.Throws<ArgumentException>(() => Avro(Make.Column<int>(name, 1))).Message);

    [Theory]
    [InlineData("nonsense")]
    [InlineData("decimal")]
    [InlineData("decimal(39,2)")]
    [InlineData("decimal(2,3)")]
    [InlineData("timestamp(s)")]
    [InlineData("int64(3)")]
    [InlineData("")]
    public void UnknownTypeNamesFail(string type) => Assert.Contains("The type of column 'A' is not known",
        Assert.Throws<ArgumentException>(() => Parquet(Make.Column<int>("A", 1), Make.Types("A", type))).Message);

    [Fact]
    public void OnlyKnownColumnsAreAccepted()
    {
        var table = Make.Column<int>("A", 1);
        Assert.Contains("names the column 'a'", Assert.Throws<ArgumentException>(() => Parquet(table, Make.Types("a", "int64"))).Message);
        Parquet(table);
        Assert.Contains("no column 'B'", Assert.Throws<ArgumentException>(() => new ParquetSource(At("a.parquet"), ["B"])).Message);
        Assert.Contains("no column 'B'", Assert.Throws<ArgumentException>(() => new ParquetSource(At("a.parquet"), null, ["B"])).Message);
        Avro(table);
        Assert.Contains("no column 'B'", Assert.Throws<ArgumentException>(() => new AvroSource(At("a.avro"), ["B"])).Message);
        Assert.Contains("no column 'B'", Assert.Throws<ArgumentException>(() => new AvroSource(At("a.avro"), null, ["B"])).Message);
        Assert.Contains("only Avro files can store", Assert.Throws<ArgumentException>(() => Parquet(table, Make.Types("A", "json"))).Message);
        Assert.Contains("at least one column", Assert.Throws<ArgumentException>(() => Parquet(new DataTable())).Message);
        Assert.Contains("no counterpart", Assert.Throws<ArgumentException>(() => Parquet(Make.Column<Version>("V", new Version(1, 0)))).Message);
    }

    [Fact]
    public void ColumnsAreReadInTheRequestedOrder()
    {
        var table = Make.EveryType(wholeMicroseconds: true);
        Parquet(table);
        Avro(table);
        foreach (RowSource source in new RowSource[] { new ParquetSource(At("a.parquet"), ["Text", "Id"]), new AvroSource(At("a.avro"), ["Text", "Id"]) })
            using (source)
            {
                var result = source.ReadAll(10, default);
                Assert.Equal(["Text", "Id"], result.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
                Assert.Equal(table.Rows[0]["Text"], result.Rows[0][0]);
                Assert.Equal(table.Rows[0]["Id"], result.Rows[0][1]);
            }
    }

    [Fact]
    public void MoreRowsThanTheLimitFail()
    {
        var table = Make.Column<int>("A", 1, 2, 3);
        Parquet(table);
        using var enough = new ParquetSource(At("a.parquet"));
        Assert.Equal(3, enough.ReadAll(3, default).Rows.Count);
        using var few = new ParquetSource(At("a.parquet"));
        Assert.Contains("more than 2 rows", Assert.Throws<InvalidOperationException>(() => few.ReadAll(2, default)).Message);
    }
}

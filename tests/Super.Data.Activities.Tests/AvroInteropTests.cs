using System.Data;
using System.Globalization;
using System.Numerics;
using Avro;
using Avro.File;
using Avro.Generic;
using Avro.Util;
using Xunit;

namespace Super.Data.Activities.Tests;

/// <summary>Exchanges files with the C# library of the Apache Avro project.</summary>
public sealed class AvroInteropTests : Folder
{
    private const string Schema = """
        {"type":"record","name":"Order","namespace":"example.sales","doc":"Synthetic","fields":[
          {"name":"Id","type":"long"},
          {"name":"Amount","type":["null",{"type":"bytes","logicalType":"decimal","precision":12,"scale":2}]},
          {"name":"State","type":{"type":"enum","name":"State","symbols":["Open","Closed"]}},
          {"name":"Hash","type":{"type":"fixed","name":"Hash","size":4}},
          {"name":"Day","type":{"type":"int","logicalType":"date"}},
          {"name":"At","type":{"type":"long","logicalType":"timestamp-micros"}},
          {"name":"Seen","type":{"type":"long","logicalType":"local-timestamp-millis"}},
          {"name":"Key","type":{"type":"string","logicalType":"uuid"}},
          {"name":"Ratio","type":"float"},
          {"name":"Tags","type":{"type":"map","values":"double"}},
          {"name":"Parent","type":["null","Order"]},
          {"name":"Mixed","type":["null","int","string",{"type":"array","items":"State"}]}]}
        """;

    private GenericRecord Order(RecordSchema schema, long id, GenericRecord? parent, object? mixed)
    {
        var order = new GenericRecord(schema);
        order.Add("Id", id);
        order.Add("Amount", id % 2 == 0 ? new AvroDecimal(-id * 1.25m) : null);
        order.Add("State", new GenericEnum((EnumSchema)schema["State"].Schema, id % 2 == 0 ? "Closed" : "Open"));
        order.Add("Hash", new GenericFixed((FixedSchema)schema["Hash"].Schema, [1, 2, 3, (byte)id]));
        order.Add("Day", new DateTime(2024, 2, 29));
        order.Add("At", new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1230));
        order.Add("Seen", new DateTime(1969, 12, 31, 23, 0, 0, DateTimeKind.Local));
        order.Add("Key", new Guid("00112233-4455-6677-8899-aabbccddeeff"));
        order.Add("Ratio", 0.1f);
        order.Add("Tags", new Dictionary<string, object> { ["a"] = 0.5 });
        order.Add("Parent", parent);
        order.Add("Mixed", mixed);
        return order;
    }

    [Theory]
    [InlineData("null")]
    [InlineData("deflate")]
    public void ReadsFilesOfTheApacheLibrary(string codec)
    {
        var schema = (RecordSchema)Avro.Schema.Parse(Schema);
        using (var writer = DataFileWriter<GenericRecord>.OpenWriter(new GenericDatumWriter<GenericRecord>(schema), At("a.avro"), Codec.CreateCodecFromString(codec)))
        {
            var state = new GenericEnum((EnumSchema)schema["State"].Schema, "Open");
            writer.Append(Order(schema, 1, null, 7));
            writer.Append(Order(schema, 2, Order(schema, 3, null, "x"), new object[] { state, state }));
            for (int i = 3; i < 5000; i++) writer.Append(Order(schema, i, null, null));
        }
        using var source = new AvroSource(At("a.avro"));
        var table = source.ReadAll(10_000, default);
        Assert.Equal(4999, table.Rows.Count);
        var row = table.Rows[1];
        Assert.Equal([2L, -2.50m, "Closed"], row.ItemArray[..3]);
        Assert.Equal([1, 2, 3, 2], (byte[])row["Hash"]);
        Assert.Equal(new DateOnly(2024, 2, 29), row["Day"]);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1230), row["At"]);
        Assert.Equal(typeof(DateTime), table.Columns["Seen"]!.DataType);
        Assert.Equal(new Guid("00112233-4455-6677-8899-aabbccddeeff"), row["Key"]);
        Assert.Equal(0.1f, row["Ratio"]);
        Assert.Equal("""{"a":0.5}""", row["Tags"]);
        Assert.StartsWith("""{"Id":3,"Amount":null,"State":"Open","Hash":"AQIDAw==","Day":"2024-02-29","At":"2024-01-02T03:04:05.000123Z",""", (string)row["Parent"]);
        Assert.Equal(["7", """["Open","Open"]""", DBNull.Value], table.Rows.Cast<DataRow>().Take(3).Select(one => one["Mixed"]));
        Assert.Equal(DBNull.Value, table.Rows[0]["Amount"]);
        // Skipped columns must not disturb the others.
        using var part = new AvroSource(At("a.avro"), ["Mixed", "Id"]);
        var picked = part.ReadAll(10_000, default);
        Assert.Equal(["""["Open","Open"]""", 2L], picked.Rows[1].ItemArray);
        Assert.Equal(4999L, picked.Rows[4998][1]);
    }

    [Theory]
    [InlineData(AvroCompression.Deflate)]
    [InlineData(AvroCompression.None)]
    public void TheApacheLibraryReadsWrittenFiles(AvroCompression compression)
    {
        var table = Make.EveryType(wholeMicroseconds: true);
        var types = new Dictionary<string, string> { ["Amount"] = "decimal(28,6)" };
        TableWriter.ToAvro(At("a.avro"), table, null, types, compression, default);
        using var reader = DataFileReader<GenericRecord>.OpenReader(At("a.avro"));
        var rows = reader.NextEntries.ToList();
        Assert.Equal(3, rows.Count);
        object? Value(int row, string name) => rows[row][name];
        Assert.Equal([true, -5, 300, 70000, 5_000_000_000L, 200, 40000, 3_000_000_000L], new[] { "Flag", "Small", "Short", "Number", "Long", "Byte", "UShort", "UInt" }.Select(name => Value(0, name)!));
        Assert.Equal(ulong.MaxValue, (ulong)AvroDecimal.ToDecimal((AvroDecimal)Value(1, "ULong")!));
        Assert.Equal([0.1f, 0.1, "Grüße, 日本 😀", "ß"], new[] { "Float", "Double", "Text", "Letter" }.Select(name => Value(0, name)!));
        Assert.Equal(1234.56m, AvroDecimal.ToDecimal((AvroDecimal)Value(0, "Amount")!));
        Assert.Equal((byte[])table.Rows[0]["Data"], (byte[])Value(0, "Data")!);
        Assert.Equal(table.Rows[0]["Id"], Value(0, "Id"));
        Assert.Equal(new DateTime(2024, 2, 29), Value(0, "Day"));
        Assert.Equal(((DateTimeOffset)table.Rows[0]["Moment"]).UtcDateTime, Value(0, "Moment"));
        Assert.Equal(((TimeOnly)table.Rows[0]["Clock"]).ToTimeSpan(), Value(0, "Clock"));
        Assert.Equal(((TimeSpan)table.Rows[0]["Span"]).Ticks, Value(0, "Span"));
        foreach (DataColumn column in table.Columns) Assert.Null(Value(2, column.ColumnName));
    }

    private static string One(string type, string more = "") => $$"""{"type":"record","name":"Row","fields":[{"name":"Value","type":{{type}}{{more}}}]}""";

    private void Write(string type, IEnumerable<object> values, Action<IFileWriter<GenericRecord>>? change = null)
    {
        var schema = (RecordSchema)Avro.Schema.Parse(One(type));
        using var writer = DataFileWriter<GenericRecord>.OpenWriter(new GenericDatumWriter<GenericRecord>(schema), At("a.avro"));
        change?.Invoke(writer);
        foreach (var value in values)
        {
            var row = new GenericRecord(schema);
            row.Add("Value", value);
            writer.Append(row);
        }
    }

    private object?[] Read(params string[] text)
    {
        using var source = new AvroSource(At("a.avro"), null, text);
        return [.. source.ReadAll(10_000, default).Rows.Cast<DataRow>().Select(row => row[0] is DBNull ? null : row[0])];
    }

    private object[] ReadWithTheApacheLibrary()
    {
        using var reader = DataFileReader<GenericRecord>.OpenReader(At("a.avro"));
        return [.. reader.NextEntries.Select(row => row["Value"])];
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(38)]
    public void RandomDecimalsAreExactOrAnError(int scale)
    {
        var numbers = Make.Decimals(new Random(100 + scale), scale);
        AvroDecimal Stored(string text) => new(BigInteger.Parse(text.Replace(".", ""), CultureInfo.InvariantCulture), scale);
        foreach (var type in new[] { "\"type\":\"bytes\"", "\"type\":\"fixed\",\"name\":\"Money\",\"size\":17" })
        {
            string schema = $$"""{{{type}},"logicalType":"decimal","precision":38,"scale":{{scale}}}""";
            Write(schema, numbers.Select(text => (object)Stored(text)));
            Assert.Equal(numbers, Read("Value"));
            var exact = numbers.Where(text => Make.Exact(text) is not null).ToArray();
            Write(schema, exact.Select(text => (object)Stored(text)));
            Assert.Equal(exact.Select(text => (object?)Make.Exact(text)), Read());
            foreach (var text in numbers.Where(text => Make.Exact(text) is null).Take(30))
            {
                Write(schema, [Stored(text)]);
                Assert.Contains("outside the range of a .NET decimal", Assert.Throws<InvalidDataException>(() => Read()).Message);
            }
            TableWriter.ToAvro(At("a.avro"), Make.Column<string>("Value", numbers), One(schema), null, default, default);
            Assert.Equal(numbers.Select(text => Stored(text).UnscaledValue), ReadWithTheApacheLibrary().Select(value => ((AvroDecimal)value).UnscaledValue));
        }
    }

    [Theory]
    [InlineData("timestamp-millis", 10_000)]
    [InlineData("timestamp-micros", 10)]
    public void RandomTimesAreExact(string logical, long step)
    {
        var times = Make.Times(new Random(7), step).Select(time => DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToArray();
        string schema = $$"""{"type":"long","logicalType":"{{logical}}"}""";
        Write(schema, times.Cast<object>());
        // The other library writes some milliseconds one too low, so compare with what it reads.
        Assert.Equal(ReadWithTheApacheLibrary().Select(time => (object?)new DateTimeOffset((DateTime)time)), Read());
        TableWriter.ToAvro(At("a.avro"), Make.Column<object>("Value", [.. times.Cast<object?>()]), One(schema), null, default, default);
        Assert.Equal(times.Cast<object>(), ReadWithTheApacheLibrary());
        Assert.Equal(times.Select(time => (object?)new DateTimeOffset(time)), Read());
    }

    [Theory]
    [InlineData("bytes", "")]
    [InlineData("fixed", ",\"name\":\"Id\",\"size\":9")]
    [InlineData("fixed", ",\"name\":\"Id\",\"size\":16")]
    public void UnsignedNumbersFitADecimalSchema(string type, string more)
    {
        ulong[] numbers = [0, 1, 127, 128, 255, 256, long.MaxValue, 1ul << 63, ulong.MaxValue];
        string schema = $$"""{"type":"{{type}}"{{more}},"logicalType":"decimal","precision":20,"scale":0}""";
        TableWriter.ToAvro(At("a.avro"), Make.Column<ulong>("Value", [.. numbers.Cast<object?>(), null]), One($"[\"null\",{schema}]"), null, default, default);
        Assert.Equal([.. numbers.Cast<object?>(), null], Read());
        Assert.Equal(numbers.Select(number => (BigInteger?)number).Append(null), ReadWithTheApacheLibrary().Select(value => ((AvroDecimal?)value)?.UnscaledValue));
    }

    // One byte holds 127, so three digits do not always fit. Such an annotation has no meaning.
    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(1, 3, false)]
    [InlineData(16, 38, true)]
    [InlineData(16, 39, false)]
    public void ADecimalHasToFitIntoItsFixedSize(int size, int precision, bool fits)
    {
        string schema = $$"""{"type":"fixed","name":"Amount","size":{{size}},"logicalType":"decimal","precision":{{precision}}}""";
        byte[] bytes = [.. new byte[size - 1], 5];
        TableWriter.ToAvro(At("a.avro"), fits ? Make.Column<decimal>("Value", 5m) : Make.Column<byte[]>("Value", bytes), One(schema), null, default, default);
        Assert.Equal(fits ? 5m : bytes, Read()[0]);
    }

    [Fact]
    public void AnUnsignedNumberCanBeTooLargeForAFixedSchema()
    {
        const string schema = """{"type":"fixed","name":"Id","size":8,"logicalType":"decimal","precision":18,"scale":0}""";
        var error = Assert.Throws<ArgumentException>(() => TableWriter.ToAvro(At("a.avro"), Make.Column<ulong>("Value", 1ul << 63), One(schema), null, default, default));
        Assert.Equal("Row 1, column 'Value': the value is outside the range of decimal(18,0).", error.Message);
        Assert.Empty(Names);
    }

    // The property names the .NET type, but another program can have changed the values.
    [Theory]
    [InlineData("uint32", 4_294_967_295, 4_294_967_296)]
    [InlineData("uint32", 0, -1)]
    public void ANamedTypeNeverCutsAValue(string type, long fits, long tooLarge)
    {
        void Change(IFileWriter<GenericRecord> writer) => writer.SetMeta(ParquetMetadata.TypesKey, $$"""{"Value":"{{type}}"}""");
        Write("\"long\"", [fits], Change);
        Assert.Equal((uint)fits, Read()[0]);
        Write("\"long\"", [tooLarge], Change);
        Assert.Equal("Row 1: the file has a value in column 'Value' that is outside the range of its type.", Assert.Throws<InvalidDataException>(() => Read()).Message);
    }

    [Theory]
    [InlineData("\"int\"", "2147483647", "2147483648", "is outside the range of int32")]
    [InlineData("\"long\"", "-9223372036854775808", "1.5", "has a fraction that int64 cannot keep")]
    [InlineData("\"bytes\"", "\"\\u00FF\"", "\"\\u0100\"", "has a character that is not a byte")]
    [InlineData("""{"type":"fixed","name":"F","size":2}""", "\"ab\"", "\"abc\"", "does not have the fixed size in the schema")]
    [InlineData("""{"type":"fixed","name":"F","size":2,"logicalType":"decimal","precision":3}""", "\"\\u00FF\\u00FE\"", "\"\"", "does not have the fixed size in the schema")]
    public void ADefaultMustFitItsType(string type, string fits, string wrong, string problem)
    {
        var table = Make.Column<int>("Id", 1);
        void WriteDefault(string value) => TableWriter.ToAvro(At("a.avro"), table,
            One(type, $",\"default\":{value}}},{{\"name\":\"Id\",\"type\":\"int\""), null, default, default);
        WriteDefault(fits);
        Assert.Equal(Read()[0] switch { decimal => "-2", byte[] bytes => fits.Contains("ab") ? "\"ab\"" : bytes is [255] ? "\"\\u00FF\"" : "", var number => number!.ToString() },
            type.Contains("decimal") ? "-2" : fits);
        Assert.Contains($"Row 1, column 'Value': the value {problem}", Assert.Throws<ArgumentException>(() => WriteDefault(wrong)).Message);
    }

    [Fact]
    public void FilesCanHoldSingleValues()
    {
        using (var writer = DataFileWriter<string>.OpenWriter(new GenericDatumWriter<string>(Avro.Schema.Parse("\"string\"")), At("a.avro")))
        {
            writer.Append("a");
            writer.Append("b");
        }
        using var source = new AvroSource(At("a.avro"));
        var table = source.ReadAll(10, default);
        Assert.Equal("value", table.Columns[0].ColumnName);
        Assert.Equal(["a", "b"], table.Rows.Cast<DataRow>().Select(row => row[0]));
    }
}

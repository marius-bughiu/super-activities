using System.Data;
using Apache.Arrow;
using Apache.Arrow.Types;
using ParquetSharp;
using ParquetSharp.Schema;
using Xunit;

namespace Super.Data.Activities.Tests;

using Compression = ParquetSharp.Compression;
using Encoding = ParquetSharp.Encoding;
using PhysicalType = ParquetSharp.PhysicalType;

/// <summary>Exchanges files with ParquetSharp, which uses the C++ implementation of Apache Arrow.</summary>
public sealed class ParquetInteropTests : Folder
{
    private const int Count = 3000;

    private DataTable Read(params string[] text)
    {
        using var source = new ParquetSource(At("a.parquet"), null, text);
        return source.ReadAll(100_000, default);
    }

    private static object?[] Values(DataTable table, int column = 0) => [.. table.Rows.Cast<DataRow>().Select(row => row[column] is DBNull ? null : row[column])];

    private void Write<T>(string? encoding, T[] values, Action<WriterPropertiesBuilder>? change = null, LogicalType? type = null)
    {
        using var builder = new WriterPropertiesBuilder();
        builder.DataPagesize(2000).Compression(Compression.Snappy);
        // The dictionary is the default of most writers.
        if (encoding is not null) builder.DisableDictionary().Encoding(Enum.Parse<Encoding>(encoding));
        change?.Invoke(builder);
        using var properties = builder.Build();
        using var file = new ParquetFileWriter(At("a.parquet"), [new Column<T>("Value", type)], null, properties);
        foreach (var part in values.Chunk(2000))
        {
            using var group = file.AppendRowGroup();
            using var column = group.NextColumn().LogicalWriter<T>();
            column.WriteBatch(part);
        }
        file.Close();
    }

    public static TheoryData<string?, ParquetDataPageVersion, Compression> Layouts()
    {
        var data = new TheoryData<string?, ParquetDataPageVersion, Compression>();
        foreach (var encoding in new[] { null, "Plain", "DeltaBinaryPacked", "ByteStreamSplit" })
            foreach (var version in Enum.GetValues<ParquetDataPageVersion>())
                foreach (var codec in new[] { Compression.Snappy, Compression.Gzip, Compression.Brotli, Compression.Zstd, Compression.Lz4, Compression.Uncompressed })
                    data.Add(encoding, version, codec);
        return data;
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void ReadsNumbersInEveryLayout(string? encoding, ParquetDataPageVersion version, Compression codec)
    {
        void Change(WriterPropertiesBuilder builder) => builder.DataPageVersion(version).Compression(codec).EnablePageChecksum();
        var random = new Random(3);
        var longs = Enumerable.Range(0, Count).Select(i => i % 11 == 0 ? (long?)null : i % 13 == 0 ? random.NextInt64(long.MinValue, long.MaxValue) : i / 50).ToArray();
        Write(encoding, longs, Change);
        Assert.Equal(longs.Cast<object?>(), Values(Read()));
        var ints = Enumerable.Range(0, Count).Select(i => i % 97 == 0 ? int.MinValue : i % 89 == 0 ? int.MaxValue : i / 9).ToArray();
        Write(encoding, ints, Change);
        Assert.Equal(ints.Cast<object?>(), Values(Read()));
        if (encoding == "DeltaBinaryPacked") return;
        var doubles = Enumerable.Range(0, Count).Select(i => i % 5 == 0 ? (double?)null : i / 7.0).ToArray();
        Write(encoding, doubles, Change);
        Assert.Equal(doubles.Cast<object?>(), Values(Read()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Plain")]
    [InlineData("DeltaLengthByteArray")]
    [InlineData("DeltaByteArray")]
    public void ReadsTextInEveryEncoding(string? encoding)
    {
        foreach (var version in Enum.GetValues<ParquetDataPageVersion>())
        {
            var texts = Enumerable.Range(0, Count).Select(i => i % 10 == 3 ? null : i % 10 == 4 ? "" : $"Kunde/{i / 100:D5}/Größe {i % 40}").ToArray();
            Write(encoding, texts, builder => builder.DataPageVersion(version));
            Assert.Equal(texts, Values(Read()));
            var bytes = texts.Select(text => text is null ? null : System.Text.Encoding.UTF8.GetBytes(text)).ToArray();
            Write(encoding, bytes, builder => builder.DataPageVersion(version));
            Assert.Equal(bytes.Cast<object?>(), Values(Read()));
        }
    }

    [Theory]
    [InlineData("Plain")]
    [InlineData("Rle")]
    public void ReadsBooleans(string encoding)
    {
        var flags = Enumerable.Range(0, Count).Select(i => i % 17 == 0 ? (bool?)null : i / 100 % 2 == 0 || i % 5 == 0).ToArray();
        Write(encoding, flags, builder => builder.DataPageVersion(ParquetDataPageVersion.V2));
        Assert.Equal(flags.Cast<object?>(), Values(Read()));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(18)]
    [InlineData(28)]
    public void ReadsDecimalsInTheirStoredForms(int precision)
    {
        var amounts = Enumerable.Range(0, 200).Select(i => (i - 100) * 1.0001m).ToArray();
        // Whole numbers for short decimals are optional in the C++ writer. It keeps bytes otherwise.
        foreach (bool integers in new[] { true, false })
        {
            using (var builder = new WriterPropertiesBuilder())
            {
                if (integers) builder.EnableStoreDecimalAsInteger();
                using var properties = builder.Build();
                var arrow = new Decimal128Array.Builder(new Decimal128Type(precision, 4));
                foreach (var amount in amounts) arrow.Append(amount);
                using var file = new ParquetSharp.Arrow.FileWriter(At("a.parquet"), new Apache.Arrow.Schema([new Apache.Arrow.Field("Value", arrow.Build().Data.DataType, true)], null), properties);
                using var batch = new RecordBatch(file.Schema, [arrow.Build()], amounts.Length);
                file.WriteRecordBatch(batch);
                file.Close();
            }
            var table = Read();
            Assert.Equal(amounts.Cast<object?>(), Values(table));
            using var source = new ParquetSource(At("a.parquet"));
            Assert.Equal($"decimal({precision},4)", source.Fields[0].Type.ToString());
        }
    }

    [Fact]
    public void ReadsTimesAndOtherTypes()
    {
        var time = new DateTime(2024, 3, 31, 2, 30, 15).AddTicks(1234560);
        Write("Plain", [time], type: LogicalType.Timestamp(false, ParquetSharp.TimeUnit.Micros));
        Assert.Equal(time, Values(Read())[0]);
        Write("Plain", [time], type: LogicalType.Timestamp(true, ParquetSharp.TimeUnit.Micros));
        Assert.Equal(new DateTimeOffset(time, TimeSpan.Zero), Values(Read())[0]);
        Write("Plain", [new ParquetSharp.Date(2024, 2, 29)]);
        Assert.Equal(new DateOnly(2024, 2, 29), Values(Read())[0]);
        Write("Plain", [new TimeSpanNanos(3_600_000_000_123)]);
        Assert.Equal("01:00:00.000000123", Values(Read("Value"))[0]);
        Assert.Contains("has nanoseconds that .NET cannot keep", Assert.Throws<InvalidDataException>(() => Read()).Message);
        var id = Guid.NewGuid();
        Write("Plain", [id]);
        Assert.Equal(id, Values(Read())[0]);
        Write("Plain", [(Half)1.5]);
        Assert.Equal(1.5f, Values(Read())[0]);
        Write("Plain", new ushort?[] { ushort.MaxValue, null });
        Assert.Equal([ushort.MaxValue, null], Values(Read()));
        Write("Plain", [ulong.MaxValue]);
        Assert.Equal(ulong.MaxValue, Values(Read())[0]);
        Write("Plain", new[] { """{"a":1}""" }, type: LogicalType.Json());
        Assert.Equal("""{"a":1}""", Values(Read())[0]);
    }

    [Fact]
    public void ReadsTheOldTimestampsOfSparkAndImpala()
    {
        // Day and nanoseconds of the day: 2000-01-01 12:34:56.123456700 and 0001-01-01.
        Int96[] times = [new(unchecked((int)(45296123456700 & 0xFFFFFFFF)), (int)(45296123456700 >> 32), 2451545), new(0, 0, 1721426)];
        using var schema = new GroupNode("schema", Repetition.Required, [new PrimitiveNode("Value", Repetition.Required, LogicalType.None(), PhysicalType.Int96)]);
        using (var builder = new WriterPropertiesBuilder())
        using (var properties = builder.Build())
        using (var file = new ParquetFileWriter(At("a.parquet"), schema, properties))
        {
            using var group = file.AppendRowGroup();
            using var column = (ColumnWriter<Int96>)group.NextColumn();
            column.WriteBatch(times);
            file.Close();
        }
        Assert.Equal([new DateTime(2000, 1, 1, 12, 34, 56).AddTicks(1234567), DateTime.MinValue], Values(Read()));
    }

    [Theory]
    [InlineData(ParquetDataPageVersion.V1)]
    [InlineData(ParquetDataPageVersion.V2)]
    public void NestedColumnsBecomeJson(ParquetDataPageVersion version)
    {
        // Lists of lists, with nulls and empty lists at each level. The page size splits the rows over many pages.
        int?[]?[]?[] rows = [.. Enumerable.Range(0, Count).Select(i => (i % 6) switch
        {
            0 => null,
            1 => [],
            2 => new int?[]?[] { null },
            3 => [[]],
            4 => [[i, null], null, [], [i + 1]],
            _ => [[null]]
        })];
        Write(null, rows, builder => builder.DataPageVersion(version));
        var expected = Enumerable.Range(0, Count).Select(i => (i % 6) switch { 0 => null, 1 => "[]", 2 => "[null]", 3 => "[[]]", 4 => $"[[{i},null],null,[],[{i + 1}]]", _ => "[[null]]" });
        Assert.Equal(expected, Values(Read()));
    }

    [Fact]
    public void GroupsAndMapsBecomeJsonObjects()
    {
        var names = new StringArray.Builder().Append("Ana \"A\"").AppendNull().Append("Ion").Build();
        var amounts = new Decimal128Array.Builder(new Decimal128Type(30, 10)).Append("12345678901234567890.1234567890").Append(1m).Append(2m).Build();
        var person = new StructArray(new StructType([new Apache.Arrow.Field("Name", names.Data.DataType, true), new Apache.Arrow.Field("Amount", amounts.Data.DataType, true)]), 3,
            [names, amounts], new ArrowBuffer.BitmapBuilder().Append(true).Append(true).Append(false).Build(), 1);
        var map = new MapArray.Builder(new MapType(StringType.Default, DoubleType.Default));
        map.Append();
        ((StringArray.Builder)map.KeyBuilder).Append("x").Append("not a number");
        ((DoubleArray.Builder)map.ValueBuilder).Append(0.1).Append(double.NaN);
        map.AppendNull();
        map.Append();
        var numbered = new MapArray.Builder(new MapType(Int32Type.Default, StringType.Default));
        numbered.Append();
        ((Int32Array.Builder)numbered.KeyBuilder).Append(7);
        ((StringArray.Builder)numbered.ValueBuilder).Append("seven");
        numbered.Append();
        numbered.Append();
        IArrowArray[] columns = [person, map.Build(), numbered.Build()];
        var schema = new Apache.Arrow.Schema([.. columns.Select((column, index) => new Apache.Arrow.Field("C" + index, column.Data.DataType, true))], null);
        using (var file = new ParquetSharp.Arrow.FileWriter(At("a.parquet"), schema))
        using (var batch = new RecordBatch(schema, columns, 3))
        {
            file.WriteRecordBatch(batch);
            file.Close();
        }
        var table = Read();
        Assert.Equal(["""{"Name":"Ana \"A\"","Amount":12345678901234567890.1234567890}""", """{"Name":null,"Amount":1.0000000000}""", null], Values(table));
        Assert.Equal(["""{"x":0.1,"not a number":"NaN"}""", null, "{}"], Values(table, 1));
        Assert.Equal(["""[{"key":7,"value":"seven"}]""", "[]", "[]"], Values(table, 2));
        Assert.All(table.Columns.Cast<DataColumn>(), column => Assert.Equal(typeof(string), column.DataType));
    }

    [Theory]
    [InlineData(ParquetCompression.Snappy)]
    [InlineData(ParquetCompression.Zstandard)]
    [InlineData(ParquetCompression.Gzip)]
    [InlineData(ParquetCompression.None)]
    public void OthersReadWrittenFiles(ParquetCompression compression)
    {
        var table = Make.EveryType();
        var types = new Dictionary<string, string> { ["Amount"] = "decimal(28,6)", ["Utc"] = "timestamp_utc(us)" };
        TableWriter.ToParquet(At("a.parquet"), table, types, compression, 2, default);
        using var checks = ReaderProperties.GetDefaultReaderProperties();
        checks.EnablePageChecksumVerification();
        using var file = new ParquetFileReader(At("a.parquet"), checks);
        Assert.Equal((3, 2), (file.FileMetaData.NumRows, file.FileMetaData.NumRowGroups));
        Assert.Equal("super-data-activities", file.FileMetaData.CreatedBy.Split(' ')[0]);
        T[] Column<T>(string name)
        {
            int index = table.Columns[name]!.Ordinal;
            return [.. Enumerable.Range(0, 2).SelectMany(group =>
            {
                using var rows = file.RowGroup(group);
                using var column = rows.Column(index).LogicalReader<T>();
                return column.ReadAll((int)rows.MetaData.NumRows);
            })];
        }
        void Check<T>(string name) where T : struct => Assert.Equal(table.Rows.Cast<DataRow>().Select(row => row[name] is T value ? value : (T?)null), Column<T?>(name));
        Check<bool>("Flag"); Check<sbyte>("Small"); Check<short>("Short"); Check<int>("Number"); Check<long>("Long");
        Check<byte>("Byte"); Check<ushort>("UShort"); Check<uint>("UInt"); Check<ulong>("ULong"); Check<float>("Float"); Check<double>("Double");
        Check<decimal>("Amount"); Check<Guid>("Id");
        Assert.Equal([table.Rows[0]["Text"], "", null], Column<string>("Text"));
        Assert.Equal<IEnumerable<string?>>(["ß", "\0", null], Column<string?>("Letter"));
        Assert.Equal<IEnumerable<byte[]?>>([[0, 255, 128], [], null], Column<byte[]?>("Data"));
        Assert.Equal([new(2024, 2, 29), new(1, 1, 1), null], Column<Date?>("Day"));
        Assert.Equal(((TimeOnly)table.Rows[0]["Clock"]).Ticks * 100, Column<TimeSpanNanos?>("Clock")[0]!.Value.Ticks);
        Assert.Equal(table.Rows[0]["Local"], Column<DateTimeNanos?>("Local")[0]!.Value.DateTime);
        Assert.Equal([((DateTime)table.Rows[0]["Utc"]).Ticks, new DateTime(1970, 1, 1).Ticks, null], Column<DateTime?>("Utc").Select(value => value?.Ticks));
        Assert.Equal([((TimeSpan)table.Rows[0]["Span"]).Ticks, long.MinValue, null], Column<long?>("Span"));
        // Older readers use the converted types.
        Assert.Equal([LogicalTypeEnum.Int, LogicalTypeEnum.Date, LogicalTypeEnum.Uuid], new[] { "Small", "Day", "Id" }.Select(name => file.FileMetaData.Schema.Column(table.Columns[name]!.Ordinal).LogicalType.Type));
    }

    [Theory]
    [InlineData(5, 2, PhysicalType.Int32)]
    [InlineData(18, 6, PhysicalType.Int64)]
    [InlineData(19, 2, PhysicalType.FixedLenByteArray)]
    [InlineData(38, 10, PhysicalType.FixedLenByteArray)]
    public async Task OthersReadWrittenDecimals(int precision, int scale, PhysicalType stored)
    {
        TableWriter.ToParquet(At("a.parquet"), Make.Column<decimal>("Value", -123.45m, 0m, 999.99m, null), Make.Types("Value", $"decimal({precision},{scale})"), default, 10, default);
        // The library closes a file on another thread, and Windows then refuses to delete it for a moment.
        using var bytes = new MemoryStream(File.ReadAllBytes(At("a.parquet")));
        using var arrow = new ParquetSharp.Arrow.FileReader(bytes);
        using var batches = arrow.GetRecordBatchReader();
        using var batch = await batches.ReadNextRecordBatchAsync();
        var values = (Decimal128Array)batch.Column(0);
        Assert.Equal([-123.45m, 0m, 999.99m, null], Enumerable.Range(0, 4).Select(values.GetValue));
        using var file = new ParquetFileReader(At("a.parquet"));
        Assert.Equal(stored, file.FileMetaData.Schema.Column(0).PhysicalType);
    }

    [Fact]
    public void DescribesTheColumns()
    {
        Write("Plain", [1.5m], type: LogicalType.Decimal(29, 3));
        using var source = new ParquetSource(At("a.parquet"));
        Assert.Equal(["Value", "decimal(29,3)", false, "Decimal", "FIXED_LEN_BYTE_ARRAY(16) (DECIMAL)"], ParquetDescription.Create(source).Rows[0].ItemArray);
    }
}

using System.Buffers.Binary;
using System.Data;
using System.Text;
using Xunit;

namespace Super.Data.Activities.Tests;

/// <summary>Files that are damaged or declare more than they hold.</summary>
public sealed class UntrustedFileTests : Folder
{
    private static byte[] Avro(string schema, byte[] body, long count = 1, string codec = "null", long? size = null)
    {
        var output = new MemoryStream();
        void Long(long value) => ThriftWriter.Varint(output, (ulong)(value << 1 ^ value >> 63));
        void Text(string text) { Long(Encoding.UTF8.GetByteCount(text)); output.Write(Encoding.UTF8.GetBytes(text)); }
        output.Write("Obj\u0001"u8);
        Long(2); Text("avro.schema"); Text(schema); Text("avro.codec"); Text(codec); Long(0);
        output.Write(new byte[16]);
        Long(count); Long(size ?? body.Length);
        output.Write(body);
        output.Write(new byte[16]);
        return output.ToArray();
    }

    private DataTable Read(byte[] content, string[]? text = null)
    {
        File.WriteAllBytes(At("file"), content);
        using var source = RowSource.Open(At("file"), null, text);
        return source.ReadAll(1_000_000, default);
    }

    private string Problem(byte[] content)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        string message = Assert.Throws<InvalidDataException>(() => Read(content)).Message;
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 << 20);
        return message;
    }

    private static byte[] Parquet(Action<ThriftWriter> metadata, byte[]? page = null)
    {
        var output = new MemoryStream();
        output.Write("PAR1"u8);
        output.Write(page ?? []);
        long start = output.Length;
        metadata(new(output));
        var tail = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(tail, (int)(output.Length - start));
        "PAR1"u8.CopyTo(tail.AsSpan(4));
        output.Write(tail);
        return output.ToArray();
    }

    [Fact]
    public void AnIndexOutsideTheDictionaryIsNeverAnotherValue()
    {
        var node = new SchemaNode { Type = PhysicalType.Int32 };
        var values = new ValueDictionary(node, [1, 0, 0, 0, 2, 0, 0, 0], 2, new());
        // Runs of one index with 32 bits each: -1 and then 0.
        byte[] indexes = [2, 255, 255, 255, 255, 2, 0, 0, 0, 0];
        var reader = new DictionaryReader(values, new(indexes, 0, indexes.Length, 32));
        Assert.Contains("points outside its dictionary", Assert.Throws<InvalidDataException>(() => reader.NextIndex()).Message);
    }

    private static void Elements(ThriftWriter thrift, params (string Name, int Children, int Repetition)[] nodes) => Elements(thrift, PhysicalType.Int32, nodes);

    private static void Elements(ThriftWriter thrift, PhysicalType type, params (string Name, int Children, int Repetition)[] nodes) =>
        thrift.List(2, ThriftType.Struct, nodes, node => thrift.Item(() =>
        {
            if (node.Children == 0) thrift.Integer(1, (int)type);
            if (type == PhysicalType.FixedByteArray) thrift.Integer(2, 1);
            thrift.Integer(3, node.Repetition);
            thrift.Text(4, node.Name);
            if (node.Children > 0) thrift.Integer(5, node.Children);
        }));

    // One required column with one page, and optionally a dictionary in front of it.
    private static byte[] OnePage(long rows, int size, int stored, int values, byte[] body, int codec = 0, int encoding = 0,
        PhysicalType type = PhysicalType.Int32, (int Size, int Count, byte[] Body)? dictionary = null)
    {
        var page = new MemoryStream();
        if (dictionary is var (bytes, count, content))
        {
            var first = new ThriftWriter(page);
            first.Item(() =>
            {
                first.Integer(1, 2); first.Integer(2, bytes); first.Integer(3, content.Length);
                first.Struct(7, () => { first.Integer(1, count); first.Integer(2, 0); });
            });
            page.Write(content);
        }
        var header = new ThriftWriter(page);
        header.Item(() =>
        {
            header.Integer(1, 0); header.Integer(2, size); header.Integer(3, stored);
            header.Struct(5, () => { header.Integer(1, values); header.Integer(2, encoding); header.Integer(3, 3); header.Integer(4, 3); });
        });
        page.Write(body);
        return Parquet(thrift => thrift.Item(() =>
        {
            thrift.Integer(1, 1);
            Elements(thrift, type, ("root", 1, 0), ("A", 0, 0));
            thrift.Long(3, rows);
            thrift.List(4, ThriftType.Struct, [0], _ => thrift.Item(() =>
            {
                thrift.List(1, ThriftType.Struct, [0], _ => thrift.Item(() => thrift.Struct(3, () =>
                {
                    thrift.Integer(1, (int)type); thrift.Integer(4, codec); thrift.Long(5, rows); thrift.Long(9, 4);
                })));
                thrift.Long(3, rows);
            }));
        }), page.ToArray());
    }

    [Fact]
    public void TheSmallestParquetFileIsReadable() => Assert.Equal(7, Read(OnePage(1, 4, 4, 1, [7, 0, 0, 0])).Rows[0][0]);

    [Fact]
    public void DeclaredSizesDoNotAllocateMemory()
    {
        Assert.Contains("a page of 2147483647 bytes. The limit is", Problem(OnePage(1, int.MaxValue, 4, 1, [0, 0, 0, 0], codec: 1)));
        Assert.Contains("ends too early", Problem(OnePage(1, 4, 100_000_000, 1, [0, 0, 0, 0], codec: 1)));
        Assert.Contains("damaged data", Problem(OnePage(1, 4, 5, 1, [0xFF, 0xFF, 0xFF, 0xFF, 0x07], codec: 1)));
        Assert.Contains("too many values", Problem(OnePage(1, 4, 4, int.MaxValue, [0, 0, 0, 0])));
        Assert.Contains("points outside its data", Problem(OnePage(long.MaxValue, 4, 4, 1, [0, 0, 0, 0])));
        Assert.Contains("negative size", Problem(OnePage(1, -1, 4, 1, [0, 0, 0, 0])));
        // A footer of 20 bytes that promises two billion columns.
        Assert.Contains("incomplete metadata", Problem(Parquet(thrift => thrift.Item(() =>
        {
            thrift.Integer(1, 1);
            thrift.List(2, ThriftType.Struct, new Huge(), _ => { });
        }))));
        Assert.Contains("a value of 9223372036854775807 bytes", Problem(Avro("\"bytes\"", [0xFE, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01])));
        Assert.Contains("a block of 1099511627776 bytes", Problem(Avro("\"int\"", [2], size: 1L << 40)));
        Assert.Contains("damaged block", Problem(Avro("\"int\"", [2], count: -1)));
    }

    // Two bytes stand for a million numbers that are all equal.
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void AShortPageCannotDeclareMoreNumbersThanValues(int encoding)
    {
        var type = encoding == 5 ? PhysicalType.Int32 : PhysicalType.ByteArray;
        const int blocks = 2000;
        var body = new MemoryStream();
        foreach (ulong number in new ulong[] { 1 << 20, 1, blocks << 20, 0 }) ThriftWriter.Varint(body, number);
        body.Write(new byte[2 * blocks]);
        Assert.Contains("a damaged page", Problem(OnePage(1, (int)body.Length, (int)body.Length, 1, body.ToArray(), encoding: encoding, type: type)));
    }

    // A small file can hold a dictionary with many millions of short values. Only its page may be allocated.
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void ADictionaryOfShortValuesStaysSmall(int width)
    {
        // One byte of a fixed width, or an empty text behind its length.
        var type = width == 1 ? PhysicalType.FixedByteArray : PhysicalType.ByteArray;
        const int size = 64 << 20;
        var packed = Compression.Gzip(new byte[size]);
        // One run with the index 5, written with 8 bits.
        var index = Compression.Gzip([8, 2, 5]);
        var content = OnePage(1, 3, index.Length, 1, index, codec: (int)ParquetCodec.Gzip, encoding: 8, type: type, dictionary: (size, size / width, packed));
        Assert.InRange(content.Length, 1, 100_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(new byte[width == 1 ? 1 : 0], (byte[])Read(content).Rows[0][0]);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, size, 4L * size);
        // More values than the page can hold.
        Assert.Contains("a damaged dictionary", Problem(OnePage(1, 3, index.Length, 1, index, codec: (int)ParquetCodec.Gzip, encoding: 8, type: type, dictionary: (8, 9, Compression.Gzip(new byte[8])))));
        Assert.Contains("outside its dictionary", Problem(OnePage(1, 3, index.Length, 1, index, codec: (int)ParquetCodec.Gzip, encoding: 8, type: type, dictionary: (8, 2, Compression.Gzip(new byte[8])))));
    }

    // Records of nothing take no bytes. A column that nobody asked for must not cost unlimited time either.
    [Fact]
    public void SkippedFieldsAreLimited()
    {
        string schema = "\"null\"";
        for (int level = 0; level < 12; level++) schema = $$"""{"type":"record","name":"R{{level}}","fields":[{"name":"a","type":{{schema}}}{{string.Concat(Enumerable.Range(0, 9).Select(i => $$""",{"name":"b{{i}}","type":{{(level == 0 ? "\"null\"" : $"\"R{level - 1}\"")}}}"""))}}]}""";
        File.WriteAllBytes(At("a"), Avro($$"""{"type":"record","name":"Row","fields":[{"name":"Id","type":"int"},{"name":"Rest","type":{{schema}}}]}""", [2]));
        using var source = RowSource.Open(At("a"), ["Id"], null);
        Assert.Contains("nested value with more than", Assert.Throws<InvalidDataException>(() => source.ReadAll(10, default)).Message);
    }

    // Items of the type null take no bytes, so a block of ten bytes can hold any number of them.
    [Fact]
    public void ItemsWithoutBytesAreLimited()
    {
        Assert.Contains("items in a nested value", Problem(Avro("""{"type":"array","items":"null"}""", [0xFE, 0xFF, 0xFF, 0xFF, 0x0F, 0])));
        Assert.Contains("more than 1000000 rows", Assert.Throws<InvalidOperationException>(() => Read(Avro("\"null\"", [], count: long.MaxValue))).Message);
    }

    // JSON writes a control character with six characters. Nothing follows the last text of a value that could notice it.
    [Theory]
    [InlineData(1_000_000, true)]
    [InlineData(12_000_000, false)]
    public void EscapedTextCountsWithItsFullLength(int length, bool fits)
    {
        using var json = new JsonText();
        json.StartList();
        json.Value(new string('\u0001', length), ColumnKind.String);
        json.EndList();
        if (fits) Assert.Equal(6 * length + 4, json.Finish().Length);
        else Assert.Contains("a nested value of 72000004 bytes", Assert.Throws<InvalidDataException>(json.Finish).Message);
    }

    [Fact]
    public void CompressedBlocksCannotGrowWithoutLimit()
    {
        // 200 MiB of zeros in less than 1 MiB.
        var zeros = new byte[1 << 20];
        var packed = new MemoryStream();
        using (var deflate = new System.IO.Compression.DeflateStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            for (int i = 0; i < 200; i++) deflate.Write(zeros);
        File.WriteAllBytes(At("bomb"), Avro("\"bytes\"", packed.ToArray(), codec: "deflate"));
        Assert.Contains("a compressed block of", Assert.Throws<InvalidDataException>(() =>
        {
            using var source = new AvroSource(At("bomb"));
            source.ReadAll(10, default);
        }).Message);
    }

    [Fact]
    public void DeepAndEndlessSchemasFail()
    {
        string deep = string.Concat(Enumerable.Repeat("""{"type":"array","items":""", 60)) + "\"int\"" + new string('}', 60);
        Assert.Contains("nested levels", Problem(Avro(deep, [.. Enumerable.Repeat((byte)2, 60), 2, .. new byte[60]])));
        Assert.Contains("too many levels", Problem(Avro(string.Concat(Enumerable.Repeat("[", 200)), [])));
        // A list whose record contains itself without an end.
        Assert.Contains("nested levels", Problem(Avro("""{"type":"record","name":"R","fields":[{"name":"Next","type":["null","R"]}]}""", [.. Enumerable.Repeat((byte)2, 10_000)])));
        Assert.Contains("nested levels", Problem(Parquet(thrift => thrift.Item(() =>
        {
            thrift.Integer(1, 1);
            Elements(thrift, [.. Enumerable.Repeat(("g", 1, 0), 100), ("leaf", 0, 0)]);
            thrift.Long(3, 0);
        }))));
        // Skipped fields of a header can also be nested.
        Assert.Contains("damaged metadata", Problem(Parquet(thrift =>
        {
            void Nest(int depth) { if (depth > 0) thrift.Struct(15, () => Nest(depth - 1)); }
            thrift.Item(() => Nest(1000));
        })));
    }

    [Theory]
    [InlineData("", "is not a Parquet file")]
    [InlineData("PAR1", "is not a Parquet file")]
    [InlineData("Id;Name\r\n1;A\r\n2;B", "is not a Parquet file")]
    [InlineData("PAR1________PARE", "is encrypted")]
    [InlineData("Obj\u0001", "is not an Avro file")]
    [InlineData("Obj\u0001aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "The file")]
    public void OtherFilesAreNamed(string content, string problem) => Assert.Contains(problem, Problem(Encoding.Latin1.GetBytes(content)));

    [Theory]
    [InlineData("bzip2")]
    [InlineData("xz")]
    [InlineData("unknown")]
    public void UnsupportedCodecsAreNamed(string codec) => Assert.Contains("Supported are deflate, snappy and zstandard", Problem(Avro("\"int\"", [2], codec: codec)));

    [Theory]
    [InlineData("{", "not valid JSON")]
    [InlineData("\"Unknown\"", "names an unknown type")]
    [InlineData("""{"type":"record","name":"R"}""", "record without fields")]
    [InlineData("""{"type":"record","name":"1","fields":[]}""", "without a valid name")]
    [InlineData("""{"type":"record","name":"R","fields":[{"name":"a","type":"int"},{"name":"a","type":"int"}]}""", "two fields with the same name")]
    [InlineData("""{"type":"record","name":"R","fields":[{"name":"Order.Id","type":"int"}]}""", "a field without a valid name")]
    [InlineData("""{"type":"enum","name":"E"}""", "enum without symbols")]
    [InlineData("""{"type":"enum","name":"E","symbols":["Open","Open"]}""", "the same symbol twice")]
    [InlineData("""{"type":"record","name":"Row","namespace":"bad namespace","fields":[]}""", "without a valid namespace")]
    [InlineData("""{"type":"enum","name":"E","symbols":["a.b"]}""", "an invalid symbol")]
    [InlineData("""["int",["int"]]""", "invalid union")]
    [InlineData("""{"type":"array"}""", "without the type of its items")]
    [InlineData("""{"type":"fixed","name":"F"}""", "negative size")]
    [InlineData("[1]", "invalid type")]
    [InlineData("{}", "a type without a name")]
    public void InvalidSchemasAreNamed(string schema, string problem) => Assert.Contains(problem, Problem(Avro(schema, [0])));

    [Fact]
    public void RareAvroTypes()
    {
        // The unscaled value 12345 and the scale 3, both inside one bytes value.
        var number = Read(Avro("""{"type":"bytes","logicalType":"big-decimal"}""", [8, 4, 0x30, 0x39, 6]));
        Assert.Equal(12.345m, number.Rows[0][0]);
        Assert.Equal("12.345", Read(Avro("""{"type":"bytes","logicalType":"big-decimal"}""", [8, 4, 0x30, 0x39, 6]), ["value"]).Rows[0][0]);
        var id = Read(Avro("""{"type":"fixed","name":"Id","size":16,"logicalType":"uuid"}""", [.. Enumerable.Range(0, 16).Select(i => (byte)i)]));
        Assert.Equal(new Guid("00010203-0405-0607-0809-0a0b0c0d0e0f"), id.Rows[0][0]);
        // An unknown logical type and an invalid decimal leave the stored type.
        Assert.Equal(1, Read(Avro("""{"type":"int","logicalType":"percent"}""", [2])).Rows[0][0]);
        Assert.Equal([5], (byte[])Read(Avro("""{"type":"bytes","logicalType":"decimal","precision":2,"scale":3}""", [2, 5])).Rows[0][0]);
        const string nanos = """{"type":"long","logicalType":"timestamp-nanos"}""";
        Assert.Contains("has nanoseconds that .NET cannot keep", Problem(Avro(nanos, [2])));
        Assert.Equal("1970-01-01T00:00:00.000000001Z", Read(Avro(nanos, [2]), ["value"]).Rows[0][0]);
        // The type of a column of single values can be a union.
        Assert.Equal("7", Read(Avro("""["int","string"]""", [0, 14])).Rows[0][0]);
    }

    [Fact]
    public void ErrorsNameThePlaceAndNoValue()
    {
        var message = Problem(Avro("""{"type":"record","name":"R","fields":[{"name":"Secret","type":"string"}]}""", [6, 0xC3, 0x28, 0x41]));
        Assert.Equal("Row 1: the file has a value in column 'Secret' that is not valid UTF-8 text.", message);
    }

    [Fact]
    public void ChecksumsFindDamage()
    {
        Assert.Equal(0xCBF43926, Crc32.Compute("123456789"u8));
        var table = Make.Column<string>("A", [.. Enumerable.Range(0, 1000).Select(i => "Text " + i)]);
        TableWriter.ToParquet(At("a.parquet"), table, null, ParquetCompression.None, 1000, default);
        TableWriter.ToAvro(At("a.avro"), table, null, null, AvroCompression.Snappy, default);
        foreach (var (name, problem) in new[] { ("a.parquet", "wrong checksum"), ("a.avro", "") })
        {
            var content = File.ReadAllBytes(At(name));
            content[content.Length / 2] ^= 1;
            Assert.Contains(problem, Problem(content));
        }
    }

    // Random damage must end in one of the documented errors, never in a crash, a hang or a large allocation.
    [Theory]
    [InlineData("parquet", 1)]
    [InlineData("parquet", 2)]
    [InlineData("avro", 1)]
    [InlineData("avro", 2)]
    public void RandomDamageIsReported(string format, int seed)
    {
        var random = new Random(seed);
        var table = Make.EveryType(wholeMicroseconds: true);
        for (int i = 0; i < 60; i++) table.ImportRow(table.Rows[i % 3]);
        if (format == "avro") TableWriter.ToAvro(At("a"), table, null, null, (AvroCompression)(seed % 4), default);
        else WriteRichParquet(table, seed);
        var original = File.ReadAllBytes(At("a"));
        int failed = 0;
        for (int round = 0; round < 1500; round++)
        {
            var content = original.ToArray();
            for (int i = 0; i <= round % 4; i++) content[random.Next(content.Length)] = (byte)random.Next(256);
            if (round % 10 == 0) content = content[..random.Next(content.Length)];
            // Keep the start, so that the damage reaches the reader.
            original.AsSpan(0, Math.Min(4, content.Length)).CopyTo(content);
            try { Read(content); }
            catch (InvalidDataException) { failed++; }
            catch (InvalidOperationException error) { Assert.Contains("more than", error.Message); }
        }
        Assert.InRange(failed, 300, 1500);
    }

    private void WriteRichParquet(DataTable table, int seed)
    {
        if (seed == 1)
        {
            TableWriter.ToParquet(At("a"), table, null, ParquetCompression.None, 20, default);
            return;
        }
        // Nested lists with a dictionary, delta encodings and the second page version.
        using var builder = new ParquetSharp.WriterPropertiesBuilder();
        builder.DataPageVersion(ParquetSharp.ParquetDataPageVersion.V2).Compression(ParquetSharp.Compression.Lz4).DisableDictionary("Delta").Encoding("Delta", ParquetSharp.Encoding.DeltaBinaryPacked)
            .DisableDictionary("Text").Encoding("Text", ParquetSharp.Encoding.DeltaByteArray);
        using var properties = builder.Build();
        ParquetSharp.Column[] columns = [new ParquetSharp.Column<int?[]>("List"), new ParquetSharp.Column<long?>("Delta"), new ParquetSharp.Column<string>("Text")];
        using var file = new ParquetSharp.ParquetFileWriter(At("a"), columns, null, properties);
        using var group = file.AppendRowGroup();
        using (var list = group.NextColumn().LogicalWriter<int?[]>()) list.WriteBatch([.. Enumerable.Range(0, 200).Select(i => new int?[] { i, null, i % 3 })]);
        using (var delta = group.NextColumn().LogicalWriter<long?>()) delta.WriteBatch([.. Enumerable.Range(0, 200).Select(i => i % 9 == 0 ? (long?)null : i * 1000L)]);
        using (var text = group.NextColumn().LogicalWriter<string>()) text.WriteBatch([.. Enumerable.Range(0, 200).Select(i => "Customer " + i)]);
        file.Close();
    }

    private sealed class Huge : IReadOnlyCollection<int>
    {
        public int Count => int.MaxValue;
        public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

using System.Buffers.Binary;

namespace Super.Data.Activities;

internal enum PhysicalType { Boolean, Int32, Int64, Int96, Float, Double, ByteArray, FixedByteArray }

internal enum ParquetCodec { None, Snappy, Gzip, Lzo, Brotli, HadoopLz4, Zstandard, Lz4 }

/// <summary>Position of the pages of one column in one row group.</summary>
internal readonly record struct ColumnChunk(PhysicalType Type, ParquetCodec Codec, long Values, long Start, bool Readable);

internal sealed record RowGroup(long Rows, ColumnChunk[] Columns);

/// <summary>Schema element and its place in the tree.</summary>
internal sealed class SchemaNode
{
    internal string Name = "";
    internal PhysicalType? Type;
    internal int Length, Repetition, Children, Converted = -1, Scale, Precision, Logical;
    internal TimeUnit Unit;
    internal bool Utc, Signed;
    internal int BitWidth;

    internal SchemaNode[] Nodes = [];
    internal int MaxDefinition, MaxRepetition;
    /// <summary>Number of the column chunk of a leaf.</summary>
    internal int Leaf = -1;

    internal bool Repeated => Repetition == 2;
    internal bool Optional => Repetition == 1;
    internal bool IsLeaf => Children == 0;
}

/// <summary>Footer of a Parquet file, from the parquet.thrift definition of parquet-format.</summary>
internal sealed class ParquetMetadata
{
    internal const string TypesKey = "super.data.types";
    internal SchemaNode Root = new();
    internal readonly List<SchemaNode> Leaves = [];
    internal readonly List<RowGroup> Groups = [];
    internal readonly Dictionary<string, string> Properties = new(StringComparer.Ordinal);
    internal long Rows;
    internal string CreatedBy = "";

    /// <summary>First byte of the footer. No page can reach behind it.</summary>
    internal long End;

    internal static ParquetMetadata Read(SourceFile file)
    {
        Span<byte> tail = stackalloc byte[8];
        if (file.Length < 12) throw new InvalidDataException("is not a Parquet file");
        file.Read(file.Length - 8, tail);
        if (tail[4..].SequenceEqual("PARE"u8)) throw new NotSupportedException("is encrypted. Encrypted Parquet files are not supported");
        if (!tail[4..].SequenceEqual("PAR1"u8)) throw new InvalidDataException("is not a Parquet file");
        int size = Limits.Check(BinaryPrimitives.ReadInt32LittleEndian(tail), Limits.Metadata, "metadata");
        var result = new ParquetMetadata { End = file.Length - 8 - size };
        if (result.End < 4) throw new InvalidDataException("has damaged metadata");
        var footer = new byte[size];
        file.Read(result.End, footer);
        result.Parse(new(footer, size));
        return result;
    }

    private void Parse(ThriftReader reader)
    {
        var elements = new List<SchemaNode>();
        reader.Struct((id, type) =>
        {
            switch (id)
            {
                case 2 when type == ThriftType.List: reader.List(Limits.SchemaNodes, "a schema", () => elements.Add(Element(reader))); break;
                case 3 when type == ThriftType.I64: Rows = reader.Integer(); break;
                case 4 when type == ThriftType.List: reader.List(int.MaxValue, "row groups", () => Groups.Add(Group(reader))); break;
                case 5 when type == ThriftType.List: reader.List(Limits.SchemaNodes, "properties", () => Property(reader)); break;
                case 6 when type == ThriftType.Binary: CreatedBy = reader.Text(); break;
                case 8: throw new NotSupportedException("is encrypted. Encrypted Parquet files are not supported");
                default: return false;
            }
            return true;
        });
        int next = 1;
        if (elements.Count == 0 || elements[0].Children < 0) throw Damaged();
        Root = elements[0];
        Tree(Root, 1, 0, 0);
        if (next != elements.Count || Groups.Any(group => group.Rows < 0 || group.Columns.Length != Leaves.Count) ||
            Groups.Sum(group => group.Rows) != Rows) throw Damaged();

        void Tree(SchemaNode node, int depth, int definition, int repetition)
        {
            if (depth > Limits.Depth) throw new InvalidDataException($"has more than {Limits.Depth} nested levels");
            if (node.Children < 0 || node.Children > elements.Count - next) throw Damaged();
            node.Nodes = new SchemaNode[node.Children];
            for (int i = 0; i < node.Nodes.Length; i++)
            {
                if (next == elements.Count) throw Damaged();
                var child = node.Nodes[i] = elements[next++];
                child.MaxDefinition = definition + (child.Repetition == 0 ? 0 : 1);
                child.MaxRepetition = repetition + (child.Repeated ? 1 : 0);
                if (child.IsLeaf && child.Type is not null)
                {
                    child.Leaf = Leaves.Count;
                    Leaves.Add(child);
                }
                // A group without columns has no values to read.
                else if (child.IsLeaf) throw Damaged();
                else Tree(child, depth + 1, child.MaxDefinition, child.MaxRepetition);
            }
        }
    }

    private static SchemaNode Element(ThriftReader reader)
    {
        var node = new SchemaNode();
        reader.Struct((id, _) =>
        {
            switch (id)
            {
                case 1: node.Type = Enum<PhysicalType>(reader.Integer()); break;
                case 2: node.Length = Limits.Check(reader.Integer(), Limits.Value, "a fixed value"); break;
                case 3: node.Repetition = (int)reader.Integer() is >= 0 and <= 2 and var known ? known : throw Damaged(); break;
                case 4: node.Name = reader.Text(); break;
                case 5: node.Children = reader.Int32(); break;
                case 6: node.Converted = reader.Int32(); break;
                case 7: node.Scale = reader.Int32(); break;
                case 8: node.Precision = reader.Int32(); break;
                case 10: Logical(reader, node); break;
                default: return false;
            }
            return true;
        });
        return node;
    }

    // A union. The number of its only field is the type.
    private static void Logical(ThriftReader reader, SchemaNode node) => reader.Struct((id, type) =>
    {
        node.Logical = id;
        if (type != ThriftType.Struct || id is not (5 or 7 or 8 or 10)) return false;
        reader.Struct((part, kind) =>
        {
            switch (id, part)
            {
                case (5, 1): node.Scale = reader.Int32(); break;
                case (5, 2): node.Precision = reader.Int32(); break;
                case (7 or 8, 1): node.Utc = reader.Boolean(); break;
                case (7 or 8, 2): reader.Struct((unit, _) =>
                {
                    node.Unit = Enum<TimeUnit>(unit - 1);
                    return false;
                }); break;
                case (10, 1): node.BitWidth = reader.SingleByte(); break;
                case (10, 2): node.Signed = reader.Boolean(); break;
                default: return false;
            }
            return true;
        });
        return true;
    });

    private static RowGroup Group(ThriftReader reader)
    {
        var columns = new List<ColumnChunk>();
        long rows = 0;
        reader.Struct((id, _) =>
        {
            switch (id)
            {
                case 1: reader.List(Limits.SchemaNodes, "columns", () => columns.Add(Chunk(reader))); break;
                case 3: rows = reader.Integer(); break;
                default: return false;
            }
            return true;
        });
        return new(rows, [.. columns]);
    }

    private static ColumnChunk Chunk(ThriftReader reader)
    {
        PhysicalType physical = 0;
        ParquetCodec codec = 0;
        long values = 0, data = 0, dictionary = 0;
        bool readable = false, external = false;
        reader.Struct((id, _) =>
        {
            if (id == 1) external = true;
            if (id != 3) return false;
            readable = true;
            reader.Struct((part, _) =>
            {
                switch (part)
                {
                    case 1: physical = Enum<PhysicalType>(reader.Integer()); break;
                    case 4: codec = Enum<ParquetCodec>(reader.Integer()); break;
                    case 5: values = reader.Integer(); break;
                    case 9: data = reader.Integer(); break;
                    case 11: dictionary = reader.Integer(); break;
                    default: return false;
                }
                return true;
            });
            return true;
        });
        if (external) throw new NotSupportedException("keeps its data in other files, which is not supported");
        return new(physical, codec, values, dictionary > 0 && dictionary < data ? dictionary : data, readable);
    }

    private void Property(ThriftReader reader)
    {
        string key = "", value = "";
        reader.Struct((id, _) =>
        {
            if (id == 1) key = reader.Text();
            else if (id == 2) value = reader.Text();
            else return false;
            return true;
        });
        Properties[key] = value;
    }

    private static T Enum<T>(long value) where T : struct, Enum => value is >= 0 and < 64 && System.Enum.IsDefined(typeof(T), (int)value)
        ? (T)System.Enum.ToObject(typeof(T), (int)value) : throw new NotSupportedException($"uses an unknown {typeof(T).Name}");

    private static InvalidDataException Damaged() => new("has damaged metadata");
}

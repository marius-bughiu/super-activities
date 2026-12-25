using System.Buffers.Binary;

namespace Super.Data.Activities;

/// <summary>Maps the types of Parquet columns to column types and stored values.</summary>
internal static class ParquetTypes
{
    private static readonly string[] LogicalNames = ["", "STRING", "MAP", "LIST", "ENUM", "DECIMAL", "DATE", "TIME", "TIMESTAMP", "INTERVAL",
        "INTEGER", "UNKNOWN", "JSON", "BSON", "UUID", "FLOAT16", "VARIANT", "GEOMETRY", "GEOGRAPHY"];

    /// <summary>Type of a leaf. The converted type of older writers applies when there is no logical type.</summary>
    internal static ColumnType Read(SchemaNode node) => node.Type switch
    {
        PhysicalType.Boolean => new(ColumnKind.Boolean),
        PhysicalType.Float => new(ColumnKind.Float),
        PhysicalType.Double => new(ColumnKind.Double),
        // Impala and older Spark versions. The day and the nanoseconds of the day, without a time zone.
        PhysicalType.Int96 => new(ColumnKind.Timestamp, TimeUnit.Nanoseconds),
        PhysicalType.Int32 => (node.Logical, node.Converted) switch
        {
            (5, _) or (0, 5) => Decimal(node),
            (6, _) or (0, 6) => new(ColumnKind.Date),
            (7, _) => new(ColumnKind.Time, node.Unit),
            (0, 7) => new(ColumnKind.Time, TimeUnit.Milliseconds),
            (10, _) => Integer(node.BitWidth, node.Signed),
            (0, >= 11 and <= 13) => Integer(8 << node.Converted - 11, false),
            (0, >= 15 and <= 17) => Integer(8 << node.Converted - 15, true),
            _ => new(ColumnKind.Int32)
        },
        PhysicalType.Int64 => (node.Logical, node.Converted) switch
        {
            (5, _) or (0, 5) => Decimal(node),
            (7, _) => new(ColumnKind.Time, node.Unit),
            (0, 8) => new(ColumnKind.Time),
            (8, _) => new(node.Utc ? ColumnKind.TimestampUtc : ColumnKind.Timestamp, node.Unit),
            (0, 9) => new(ColumnKind.TimestampUtc, TimeUnit.Milliseconds),
            (0, 10) => new(ColumnKind.TimestampUtc),
            (10, _) => Integer(node.BitWidth, node.Signed),
            (0, 14) => new(ColumnKind.UInt64),
            _ => new(ColumnKind.Int64)
        },
        _ => (node.Logical, node.Converted) switch
        {
            (1 or 4 or 12, _) or (0, 0 or 4 or 19) => new(ColumnKind.String),
            (5, _) or (0, 5) => Decimal(node),
            (14, _) when node.Length == 16 => new(ColumnKind.Uuid),
            (15, _) when node.Length == 2 => new(ColumnKind.Float),
            _ => new(ColumnKind.Binary)
        }
    };

    private static ColumnType Decimal(SchemaNode node) =>
        node.Precision is >= 1 and <= 1000 && node.Scale >= 0 && node.Scale <= node.Precision ? new(ColumnKind.Decimal, Precision: node.Precision, Scale: node.Scale)
        : throw new InvalidDataException("has a decimal with an invalid precision or scale");

    private static ColumnType Integer(int width, bool signed) => new((width, signed) switch
    {
        (8, true) => ColumnKind.Int8,
        (16, true) => ColumnKind.Int16,
        (32, true) => ColumnKind.Int32,
        (64, true) => ColumnKind.Int64,
        (8, false) => ColumnKind.UInt8,
        (16, false) => ColumnKind.UInt16,
        (32, false) => ColumnKind.UInt32,
        (64, false) => ColumnKind.UInt64,
        _ => throw new InvalidDataException("has an integer with an invalid width")
    });

    /// <summary>Names the type in the words of the Parquet format.</summary>
    internal static string Describe(SchemaNode node)
    {
        if (!node.IsLeaf) return node.Logical is 2 or 3 or 16 ? LogicalNames[node.Logical] : node.Converted switch { 1 or 2 => "MAP", 3 => "LIST", _ => "group" };
        string physical = node.Type switch
        {
            PhysicalType.ByteArray => "BYTE_ARRAY",
            PhysicalType.FixedByteArray => $"FIXED_LEN_BYTE_ARRAY({node.Length})",
            var type => type.ToString()!.ToUpperInvariant()
        };
        string logical = node.Logical > 0 && node.Logical < LogicalNames.Length ? LogicalNames[node.Logical]
            : node.Converted switch { -1 => "", 0 => "UTF8", 4 => "ENUM", 5 => "DECIMAL", 6 => "DATE", 7 or 8 => "TIME", 9 or 10 => "TIMESTAMP", 19 => "JSON", 20 => "BSON", 21 => "INTERVAL", _ => "INTEGER" };
        return logical.Length == 0 ? physical : $"{physical} ({logical})";
    }

    /// <summary>Converts a value from a page to the .NET type of its column, or to its exact text.</summary>
    internal static object Value(SchemaNode node, ColumnType type, bool asText, long bits, scoped ReadOnlySpan<byte> bytes)
    {
        Span<byte> buffer = stackalloc byte[8];
        switch (node.Type)
        {
            case PhysicalType.Int32 or PhysicalType.Int64 when type.Kind == ColumnKind.Decimal:
                BinaryPrimitives.WriteInt64BigEndian(buffer, bits);
                bytes = buffer;
                break;
            // Unsigned columns store their bits in a signed number.
            case PhysicalType.Int32 when type.Kind is ColumnKind.UInt8 or ColumnKind.UInt16 or ColumnKind.UInt32:
                bits = (uint)bits;
                break;
            case PhysicalType.Int96:
                long nanoseconds = BinaryPrimitives.ReadInt64LittleEndian(bytes), day = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]) - 2440588L;
                // The day alone can leave the range of 64-bit nanoseconds, so .NET ticks take over here.
                if (Math.Abs(day) > 106000)
                {
                    if (nanoseconds % 1000 != 0) throw new FormatException("has a time that .NET cannot keep");
                    type = type with { Unit = TimeUnit.Microseconds };
                    bits = checked(day * type.UnitsPerDay + nanoseconds / 1000);
                }
                else bits = checked(day * type.UnitsPerDay + nanoseconds);
                break;
            case PhysicalType.FixedByteArray when type.Kind == ColumnKind.Float:
                bits = BitConverter.SingleToInt32Bits((float)BitConverter.ToHalf(bytes));
                break;
        }
        return asText ? TextValue.Format(bits, bytes, type) : Cell.ToObject(bits, bytes, type);
    }
}

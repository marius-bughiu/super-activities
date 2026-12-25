namespace Super.Data.Activities;

internal enum ThriftType { Stop, True, False, Byte, I16, I32, I64, Double, Binary, List, Set, Map, Struct }

/// <summary>
/// Reads the Thrift compact protocol that Parquet uses for its metadata. Data that ends too early throws an
/// EndOfStreamException, and a page header is then read again with more bytes.
/// </summary>
internal sealed class ThriftReader(byte[] data, int length)
{
    private const int MaxDepth = 32;
    private bool _boolean;
    private int _depth;

    internal int Position { get; private set; }

    /// <summary>Calls the visitor for each field. The visitor returns false for a field that it does not read.</summary>
    internal void Struct(Func<int, ThriftType, bool> visit)
    {
        if (++_depth > MaxDepth) throw Damaged();
        for (int id = 0; ;)
        {
            int header = Byte();
            if (header == 0) break;
            id = header >> 4 == 0 ? (int)Integer() : id + (header >> 4);
            var type = (ThriftType)(header & 15);
            if (type is ThriftType.True or ThriftType.False) _boolean = type == ThriftType.True;
            if (!visit(id, type)) Skip(type, inField: true);
        }
        _depth--;
    }

    /// <summary>Calls the visitor for each item.</summary>
    internal void List(int limit, string what, Action item)
    {
        var (count, _) = ListHeader();
        Limits.Check(count, limit, what);
        for (int i = 0; i < count; i++) item();
    }

    /// <summary>Value of a boolean field, which is part of the field header.</summary>
    internal bool Boolean() => _boolean;

    internal long Integer()
    {
        ulong value = Varint();
        return (long)(value >> 1) ^ -(long)(value & 1);
    }

    internal int Int32() => checked((int)Integer());

    internal byte SingleByte() => (byte)Byte();

    internal ReadOnlySpan<byte> Binary()
    {
        ulong size = Varint();
        if (size > (ulong)(length - Position)) throw End();
        var result = data.AsSpan(Position, (int)size);
        Position += (int)size;
        return result;
    }

    internal string Text() => Cell.ToText(Binary());

    private (long Count, ThriftType Type) ListHeader()
    {
        int header = Byte();
        long count = header >> 4 == 15 ? checked((long)Varint()) : header >> 4;
        // Every item takes at least one byte.
        return count <= length - Position ? (count, (ThriftType)(header & 15)) : throw End();
    }

    private void Skip(ThriftType type, bool inField = false)
    {
        switch (type)
        {
            case ThriftType.True or ThriftType.False:
                if (!inField) Byte();
                break;
            case ThriftType.Byte: Byte(); break;
            case ThriftType.I16 or ThriftType.I32 or ThriftType.I64: Varint(); break;
            case ThriftType.Double:
                if (length - Position < 8) throw End();
                Position += 8;
                break;
            case ThriftType.Binary: Binary(); break;
            case ThriftType.Struct: Struct((_, _) => false); break;
            case ThriftType.List or ThriftType.Set:
                var (count, item) = ListHeader();
                if (++_depth > MaxDepth) throw Damaged();
                for (long i = 0; i < count; i++) Skip(item);
                _depth--;
                break;
            case ThriftType.Map:
                ulong pairs = Varint();
                if (pairs == 0) break;
                if (pairs > (ulong)(length - Position)) throw End();
                int types = Byte();
                if (++_depth > MaxDepth) throw Damaged();
                for (ulong i = 0; i < pairs; i++)
                {
                    Skip((ThriftType)(types >> 4));
                    Skip((ThriftType)(types & 15));
                }
                _depth--;
                break;
            default: throw Damaged();
        }
    }

    private int Byte() => Position < length ? data[Position++] : throw End();

    private ulong Varint()
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            int next = Byte();
            value |= (ulong)(next & 127) << shift;
            if (next < 128) return value;
        }
        throw Damaged();
    }

    private static EndOfStreamException End() => new("has incomplete metadata");
    private static InvalidDataException Damaged() => new("has damaged metadata");
}

/// <summary>Writes the Thrift compact protocol. Fields must be written in the order of their numbers.</summary>
internal sealed class ThriftWriter(Stream output)
{
    private int _last;

    internal void Integer(int id, long value, ThriftType type = ThriftType.I32)
    {
        Field(id, type);
        if (type == ThriftType.Byte) output.WriteByte((byte)value);
        else Signed(value);
    }

    internal void Long(int id, long value) => Integer(id, value, ThriftType.I64);

    internal void Boolean(int id, bool value) => Field(id, value ? ThriftType.True : ThriftType.False);

    internal void Text(int id, string value)
    {
        Field(id, ThriftType.Binary);
        Item(value);
    }

    internal void Struct(int id, Action content)
    {
        Field(id, ThriftType.Struct);
        Item(content);
    }

    internal void List<T>(int id, ThriftType type, IReadOnlyCollection<T> items, Action<T> write)
    {
        Field(id, ThriftType.List);
        if (items.Count < 15) output.WriteByte((byte)(items.Count << 4 | (int)type));
        else
        {
            output.WriteByte((byte)(0xF0 | (int)type));
            Varint(output, (ulong)items.Count);
        }
        foreach (var item in items) write(item);
    }

    internal void Item(Action content)
    {
        int last = _last;
        _last = 0;
        content();
        output.WriteByte(0);
        _last = last;
    }

    internal void Item(string value)
    {
        var bytes = Cell.Utf8.GetBytes(value);
        Varint(output, (ulong)bytes.Length);
        output.Write(bytes);
    }

    internal void Item(long value) => Signed(value);

    internal static void Varint(Stream output, ulong value)
    {
        for (; value >= 128; value >>= 7) output.WriteByte((byte)(value | 128));
        output.WriteByte((byte)value);
    }

    private void Signed(long value) => Varint(output, (ulong)(value << 1 ^ value >> 63));

    private void Field(int id, ThriftType type)
    {
        output.WriteByte((byte)(id - _last << 4 | (int)type));
        _last = id;
    }
}

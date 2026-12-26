using System.Buffers.Binary;

namespace Super.Data.Activities;

/// <summary>Reads numbers in the hybrid of run-length and bit-packed runs, one at a time.</summary>
internal sealed class HybridReader(byte[] data, int position, int end, int width)
{
    private int _left;
    private int _bit;
    private bool _packed;
    private int _value;

    internal int Next()
    {
        while (_left == 0) Start();
        _left--;
        if (!_packed) return _value;
        // Bits are packed from the lowest one up.
        long window = 0;
        int start = position + (_bit >> 3);
        for (int i = 0; i < 5 && start + i < end; i++) window |= (long)data[start + i] << 8 * i;
        int result = (int)(window >> (_bit & 7) & (1L << width) - 1);
        _bit += width;
        if (_left == 0) position += _bit >> 3;
        return result;
    }

    private void Start()
    {
        uint header = 0;
        for (int shift = 0; ; shift += 7)
        {
            if (shift > 28) throw new InvalidDataException("has a damaged run");
            byte next = position < end ? data[position++] : throw new InvalidDataException("has a page that ends too early");
            header |= (uint)(next & 127) << shift;
            if (next < 128) break;
        }
        _packed = (header & 1) != 0;
        if (_packed)
        {
            long bytes = (long)(header >> 1) * width;
            // The last run can leave out bytes that hold no values.
            _left = (int)Math.Min((header >> 1) * 8L, width == 0 ? int.MaxValue : Math.Min(bytes, end - position) * 8 / width);
            _bit = 0;
            if (width > 0 && _left == 0 && header > 1) throw new InvalidDataException("has a page that ends too early");
            return;
        }
        _left = (int)(header >> 1);
        _value = 0;
        if ((width + 7) / 8 > end - position) throw new InvalidDataException("has a page that ends too early");
        for (int i = 0; i < (width + 7) / 8; i++) _value |= data[position++] << 8 * i;
    }
}

/// <summary>Reads the values of one page in order. Fixed-size numbers are in bits, all others in the returned bytes.</summary>
internal abstract class ValueReader
{
    internal abstract ReadOnlySpan<byte> Next(out long bits);

    /// <summary>Index in the dictionary, or -1.</summary>
    internal virtual int NextIndex() => -1;

    internal static int Width(SchemaNode node) => node.Type switch
    {
        PhysicalType.Int32 or PhysicalType.Float => 4,
        PhysicalType.Int64 or PhysicalType.Double => 8,
        PhysicalType.Int96 => 12,
        PhysicalType.FixedByteArray => node.Length,
        _ => 0
    };

    internal static long Number(ReadOnlySpan<byte> bytes) => bytes.Length switch
    {
        4 => BinaryPrimitives.ReadInt32LittleEndian(bytes),
        8 => BinaryPrimitives.ReadInt64LittleEndian(bytes),
        _ => 0
    };
}

internal sealed class PlainReader(SchemaNode node, byte[] data, int position, int end) : ValueReader
{
    private readonly int _width = Width(node);
    private readonly bool _boolean = node.Type == PhysicalType.Boolean, _sized = node.Type == PhysicalType.ByteArray;
    private int _bit;

    internal override ReadOnlySpan<byte> Next(out long bits)
    {
        bits = 0;
        if (_boolean)
        {
            if (position + (_bit >> 3) >= end) throw Short();
            bits = data[position + (_bit >> 3)] >> (_bit & 7) & 1;
            _bit++;
            return default;
        }
        int size = _width;
        if (_sized)
        {
            if (end - position < 4) throw Short();
            size = Limits.Check(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position)), Limits.Value, "a value");
            position += 4;
        }
        if (size > end - position) throw Short();
        var value = data.AsSpan(position, size);
        position += size;
        bits = Number(value);
        return value;
    }

    private static InvalidDataException Short() => new("has a page that ends too early");
}

/// <summary>Values that a dictionary page lists once.</summary>
internal sealed class ValueDictionary
{
    private readonly byte[] _data;
    private readonly int _width, _count;
    /// <summary>End of each value with a length in front of it. Values of one width need no list.</summary>
    private readonly int[]? _ends;
    private readonly object?[]? _objects;
    private readonly PageBudget _budget;

    internal ValueDictionary(SchemaNode node, byte[] data, int count, PageBudget budget)
    {
        (_data, _width, _count, _budget) = (data, ValueReader.Width(node), count, budget);
        if (node.Type == PhysicalType.ByteArray)
        {
            _ends = new int[count];
            var reader = new PlainReader(node, data, 0, data.Length);
            int position = 0;
            for (int i = 0; i < count; i++) _ends[i] = position += 4 + reader.Next(out _).Length;
        }
        else if (_width == 0 || (long)count * _width > data.Length) throw new InvalidDataException("has a damaged dictionary");
        // A large dictionary repeats few values, so it can do without.
        if (budget.TryKeep(8L * count)) _objects = new object?[count];
    }

    /// <summary>
    /// Bytes for the page and the places of its values, known before anything is allocated. A small compressed page
    /// can hold many millions of short values.
    /// </summary>
    internal static long Memory(SchemaNode node, int size, int count)
    {
        // A value takes at least four bytes for its length, or its fixed width.
        bool sized = node.Type == PhysicalType.ByteArray;
        if (count < 0 || count > size / Math.Max(1, sized ? 4 : ValueReader.Width(node))) throw new InvalidDataException("has a damaged dictionary");
        return size + (sized ? 4L * count : 0);
    }

    /// <summary>Converted value, if it was kept. Repeated text is then one string in memory. An array is never kept, because a workflow can change it.</summary>
    internal object? Kept(int index) => _objects?[index];

    internal void Keep(int index, object value)
    {
        if (_objects is not null && value is not byte[] && _budget.TryKeep(value is string text ? 32 + 2L * text.Length : 32)) _objects[index] = value;
    }

    internal ReadOnlySpan<byte> this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new InvalidDataException("has a page that points outside its dictionary");
            if (_ends is null) return _data.AsSpan(index * _width, _width);
            int start = (index == 0 ? 0 : _ends[index - 1]) + 4;
            return _data.AsSpan(start, _ends[index] - start);
        }
    }
}

internal sealed class DictionaryReader(ValueDictionary dictionary, HybridReader indexes) : ValueReader
{
    // Indexes can have 32 bits. A negative one is damaged and must not look like a value without a dictionary.
    internal override int NextIndex() => indexes.Next() is >= 0 and var index ? index : throw new InvalidDataException("has a page that points outside its dictionary");

    internal override ReadOnlySpan<byte> Next(out long bits)
    {
        var value = dictionary[NextIndex()];
        bits = Number(value);
        return value;
    }
}

internal sealed class BooleanRunReader(HybridReader runs) : ValueReader
{
    internal override ReadOnlySpan<byte> Next(out long bits)
    {
        bits = runs.Next();
        return default;
    }
}

/// <summary>Numbers as differences in bit-packed blocks (DELTA_BINARY_PACKED).</summary>
internal sealed class DeltaReader : ValueReader
{
    private readonly byte[] _data;
    private readonly int _end, _perMini, _minis;
    private readonly bool _narrow;
    private int _position, _widths, _mini, _inMini, _bit;
    private long _left, _least, _value;
    private bool _first = true;

    /// <param name="data">Bytes of the page.</param>
    /// <param name="position">First byte of the numbers.</param>
    /// <param name="end">First byte behind the page.</param>
    /// <param name="narrow">The numbers have 32 bits.</param>
    /// <param name="most">Values of the page. The numbers have a count of their own, which a damaged file can set to anything.</param>
    internal DeltaReader(byte[] data, int position, int end, bool narrow, int most)
    {
        (_data, _position, _end, _narrow) = (data, position, end, narrow);
        long block = (long)Varint();
        _minis = Limits.Check((long)Varint(), 4096, "miniblocks");
        _left = (long)Varint();
        if (_minis == 0 || block <= 0 || block > 1 << 20 || block % _minis != 0 || block / _minis % 8 != 0 || _left < 0 || _left > most) throw new InvalidDataException("has a damaged page");
        _perMini = (int)(block / _minis);
        _value = Signed();
        _mini = _minis;
    }

    /// <summary>
    /// First byte behind the numbers. Steps over whole miniblocks, because two bytes can stand for a million numbers.
    /// Use a reader of its own for it.
    /// </summary>
    internal int FindEnd()
    {
        for (long left = _left - 1; left > 0;)
        {
            Signed();
            int widths = _position;
            _position += _minis;
            // The last miniblock is complete. Widths of unused ones do not count.
            for (int mini = 0; mini < _minis && left > 0; mini++, left -= _perMini) _position = EndOfMini(_data[widths + mini]);
        }
        return _position;
    }

    private int EndOfMini(int width)
    {
        long end = _position + (long)_perMini * width / 8;
        return width <= 64 && end <= _end ? (int)end : throw new InvalidDataException("has a damaged page");
    }

    internal override ReadOnlySpan<byte> Next(out long bits)
    {
        bits = Next();
        return default;
    }

    internal long Next()
    {
        if (_left-- <= 0) throw new InvalidDataException("has a page that ends too early");
        if (_first)
        {
            _first = false;
            return _value;
        }
        if (_inMini == _perMini)
        {
            _position = EndOfMini(_data[_widths + _mini]);
            (_mini, _inMini) = (_mini + 1, 0);
        }
        if (_mini >= _minis)
        {
            _least = Signed();
            _widths = _position;
            _position += _minis;
            (_mini, _inMini) = (0, 0);
        }
        int width = _data[_widths + _mini];
        if (_inMini == 0)
        {
            _bit = 0;
            EndOfMini(width);
        }
        ulong delta = 0;
        for (int read = 0; read < width;)
        {
            int available = Math.Min(8 - (_bit & 7), width - read);
            delta |= (ulong)(_data[_position + (_bit >> 3)] >> (_bit & 7) & (1 << available) - 1) << read;
            read += available;
            _bit += available;
        }
        _inMini++;
        // The format wants overflow to wrap, in the width of the column.
        _value = unchecked(_value + _least + (long)delta);
        return _narrow ? _value = (int)_value : _value;
    }

    private ulong Varint()
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (_position >= _end) break;
            byte next = _data[_position++];
            value |= (ulong)(next & 127) << shift;
            if (next < 128) return value;
        }
        throw new InvalidDataException("has a damaged page");
    }

    private long Signed()
    {
        ulong value = Varint();
        return (long)(value >> 1) ^ -(long)(value & 1);
    }
}

/// <summary>Text with all lengths first, and optionally with the start of the previous value left out.</summary>
internal sealed class DeltaTextReader : ValueReader
{
    private readonly byte[] _data;
    private readonly int _end;
    private readonly DeltaReader? _prefixes;
    private readonly DeltaReader _lengths;
    private int _position;
    private byte[] _previous = [];
    private int _size;

    internal DeltaTextReader(byte[] data, int position, int end, bool prefixes, int most)
    {
        (_data, _end) = (data, end);
        if (prefixes) _prefixes = Numbers(ref position);
        _lengths = Numbers(ref position);
        // The values start behind the lengths.
        _position = position;

        DeltaReader Numbers(ref int start)
        {
            var result = new DeltaReader(data, start, end, narrow: true, most);
            start = new DeltaReader(data, start, end, narrow: true, most).FindEnd();
            return result;
        }
    }

    internal override ReadOnlySpan<byte> Next(out long bits)
    {
        bits = 0;
        int size = Limits.Check(_lengths.Next(), Math.Min(_end - _position, Limits.Value), "a value");
        var value = _data.AsSpan(_position, size);
        _position += size;
        if (_prefixes is null) return value;
        int prefix = Limits.Check(_prefixes.Next(), _size, "a repeated start");
        int total = Limits.Check((long)prefix + size, Limits.Value, "a value");
        if (total > _previous.Length) Array.Resize(ref _previous, Math.Max(total, 256));
        value.CopyTo(_previous.AsSpan(prefix));
        _size = total;
        return _previous.AsSpan(0, total);
    }
}

/// <summary>Numbers with all first bytes, then all second bytes and so on.</summary>
internal sealed class SplitReader(byte[] data, int position, int end, int width) : ValueReader
{
    private readonly byte[] _value = new byte[width];
    private readonly int _count = width == 0 ? 0 : (end - position) / width;
    private int _index;

    internal override ReadOnlySpan<byte> Next(out long bits)
    {
        if (_index >= _count) throw new InvalidDataException("has a page that ends too early");
        for (int i = 0; i < width; i++) _value[i] = data[position + i * _count + _index];
        _index++;
        bits = Number(_value);
        return _value;
    }
}

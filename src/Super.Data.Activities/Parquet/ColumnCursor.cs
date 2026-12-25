using System.Buffers.Binary;
using System.IO.Compression;

namespace Super.Data.Activities;

/// <summary>
/// Walks through the entries of one column in one row group. An entry has a repetition and a definition level,
/// and a value if the definition level is the highest one. Only the current page is in memory.
/// </summary>
internal sealed class ColumnCursor
{
    private readonly SourceFile _file;
    private readonly SchemaNode _node;
    private readonly ColumnChunk _chunk;
    private readonly long _end;
    private readonly PageBudget _budget;

    private long _position, _entries;
    private int _inPage;
    private byte[] _page = [];
    private ValueDictionary? _dictionary;
    private long _dictionaryBytes;
    private HybridReader? _repetitions, _definitions;
    private ValueReader? _values;
    private ColumnType? _type;
    private bool _asText;

    internal ColumnCursor(SourceFile file, SchemaNode node, ColumnChunk chunk, long end, PageBudget budget)
    {
        (_file, _node, _chunk, _end, _budget) = (file, node, chunk, end, budget);
        if (!chunk.Readable) throw new NotSupportedException("is encrypted. Encrypted Parquet files are not supported");
        if (chunk.Type != node.Type || chunk.Values < 0) throw new InvalidDataException("has damaged metadata");
        _position = chunk.Start;
        _entries = chunk.Values;
        Advance();
    }

    /// <summary>False after the last entry of the row group.</summary>
    internal bool HasEntry { get; private set; }

    internal int Repetition { get; private set; }

    internal int Definition { get; private set; }

    internal bool HasValue => HasEntry && Definition == _node.MaxDefinition;

    /// <summary>Returns the current value and moves to the next entry.</summary>
    internal object Take(ColumnType type, bool asText)
    {
        if (!HasValue) throw new InvalidDataException("has levels that do not match its schema");
        (_type, _asText) = (type, asText);
        object result;
        int index = _values!.NextIndex();
        if (index >= 0)
        {
            var bytes = _dictionary![index];
            if (_dictionary.Kept(index) is { } kept) result = kept;
            else _dictionary.Keep(index, result = Convert(ValueReader.Number(bytes), bytes));
        }
        else
        {
            var bytes = _values.Next(out long bits);
            result = Convert(bits, bytes);
        }
        Advance();
        return result;
    }

    private object Convert(long bits, ReadOnlySpan<byte> bytes) => ParquetTypes.Value(_node, _type!, _asText, bits, bytes);

    /// <summary>Moves to the next entry. The value of the current one must have been taken.</summary>
    internal void Advance()
    {
        while (_inPage == 0)
        {
            if (_entries == 0)
            {
                HasEntry = false;
                (Repetition, Definition) = (0, 0);
                _budget.Release(this);
                (_page, _dictionary) = ([], null);
                return;
            }
            ReadPage();
        }
        _inPage--;
        _entries--;
        HasEntry = true;
        Repetition = _repetitions?.Next() ?? 0;
        Definition = _definitions?.Next() ?? 0;
        if (Repetition > _node.MaxRepetition || Definition > _node.MaxDefinition) throw new InvalidDataException("has a damaged page");
    }

    private void ReadPage()
    {
        var page = ReadHeader();
        int size = Limits.Check(page.Size, Limits.Block, "a page"), stored = Limits.Check(page.Stored, Limits.Block + (64 << 10), "a page");
        if (page.Kind is not (0 or 2 or 3))
        {
            // Index pages hold no values.
            _position += stored;
            return;
        }
        // The second page version can leave single pages uncompressed.
        bool compressed = _chunk.Codec != ParquetCodec.None && (page.Kind != 3 || page.Compressed), dictionary = page.Kind == 2;
        if (!compressed) size = stored;
        if (!dictionary && (page.Values < 0 || page.Values > _entries)) throw new InvalidDataException("has a page with too many values");
        if (stored > _end - _position) throw new InvalidDataException("has a page that ends too early");
        _budget.Reserve(this, dictionary ? ValueDictionary.Memory(_node, size, page.Values) : size + _dictionaryBytes);
        var raw = new byte[stored];
        _file.Read(_position, raw);
        _position += stored;
        if (page.Crc is { } crc && Crc32.Compute(raw) != crc) throw new InvalidDataException("has a page with a wrong checksum");

        // The second page version keeps its levels in front of the compressed values.
        int levels = page.Kind == 3 ? Limits.Check((long)page.RepetitionBytes + page.DefinitionBytes, Math.Min(size, stored), "levels") : 0;
        if (page.RepetitionBytes < 0 || page.DefinitionBytes < 0) throw new InvalidDataException("has a damaged page");
        byte[] data = raw;
        if (compressed)
        {
            data = new byte[size];
            raw.AsSpan(0, levels).CopyTo(data);
            int written = stored == levels ? 0 : Decompress(raw, levels, data.AsSpan(levels));
            if (written != size - levels) throw new InvalidDataException("has a damaged compressed block");
        }
        if (dictionary)
        {
            if (_dictionary is not null || page.Encoding is not (0 or 2)) throw new InvalidDataException("has a damaged dictionary");
            (_dictionary, _dictionaryBytes) = (new(_node, data, page.Values, _budget), ValueDictionary.Memory(_node, size, page.Values));
            return;
        }
        (_page, _inPage) = (data, page.Values);
        int position = 0;
        if (page.Kind == 3)
        {
            _repetitions = Levels(_node.MaxRepetition, 0, page.RepetitionBytes);
            _definitions = Levels(_node.MaxDefinition, page.RepetitionBytes, levels);
            position = levels;
        }
        else
        {
            _repetitions = LevelsWithLength(_node.MaxRepetition, page.RepetitionEncoding, size, ref position);
            _definitions = LevelsWithLength(_node.MaxDefinition, page.DefinitionEncoding, size, ref position);
        }
        _values = Values(page.Encoding, position, size, page.Values);
    }

    private HybridReader? Levels(int highest, int start, int end) => highest == 0 ? null : new(_page, start, end, Width(highest));

    private HybridReader? LevelsWithLength(int highest, int encoding, int size, ref int position)
    {
        if (highest == 0) return null;
        if (encoding != 3) throw new NotSupportedException("uses the BIT_PACKED encoding for levels, which writers stopped using");
        int start = position + 4;
        if (start > size) throw new InvalidDataException("has a page that ends too early");
        position = start + Limits.Check(BinaryPrimitives.ReadInt32LittleEndian(_page.AsSpan(position)), size - start, "levels");
        return Levels(highest, start, position);
    }

    private static int Width(int highest) => 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)highest);

    private ValueReader Values(int encoding, int position, int end, int count)
    {
        // A page of nulls can have no bytes for values.
        if (position == end) return new PlainReader(_node, _page, position, end);
        switch (encoding)
        {
            case 0: return new PlainReader(_node, _page, position, end);
            case 2 or 8:
                int width = _page[position];
                if (_dictionary is null || width > 32) throw new InvalidDataException("has a damaged dictionary");
                return new DictionaryReader(_dictionary, new(_page, position + 1, end, width));
            case 3 when _node.Type == PhysicalType.Boolean:
                position += 4;
                if (position > end) throw new InvalidDataException("has a page that ends too early");
                return new BooleanRunReader(new(_page, position, end, 1));
            case 5 when _node.Type is PhysicalType.Int32 or PhysicalType.Int64: return new DeltaReader(_page, position, end, _node.Type == PhysicalType.Int32, count);
            case 6 when _node.Type == PhysicalType.ByteArray: return new DeltaTextReader(_page, position, end, prefixes: false, count);
            case 7 when _node.Type is PhysicalType.ByteArray or PhysicalType.FixedByteArray: return new DeltaTextReader(_page, position, end, prefixes: true, count);
            case 9 when ValueReader.Width(_node) is > 0 and var size: return new SplitReader(_page, position, end, size);
            default: throw new NotSupportedException($"uses the encoding {encoding} in a way that is not supported");
        }
    }

    private int Decompress(byte[] raw, int start, Span<byte> output)
    {
        var data = raw.AsSpan(start);
        switch (_chunk.Codec)
        {
            case ParquetCodec.Snappy: return Compression.Unsnappy(data, output);
            case ParquetCodec.Zstandard: return Compression.Unzstandard(data, output);
            case ParquetCodec.Lz4: return Compression.Unlz4(data, output);
            case ParquetCodec.Brotli: return BrotliDecoder.TryDecompress(data, output, out int written) ? written : throw new InvalidDataException("has a damaged compressed block");
            case ParquetCodec.Gzip:
                using (var gzip = new GZipStream(new MemoryStream(raw, start, raw.Length - start), CompressionMode.Decompress)) return Compression.Read(gzip, output);
            default: throw new NotSupportedException($"uses the compression {_chunk.Codec}, which is not supported. Supported are Snappy, Gzip, Brotli, Zstandard and LZ4_RAW");
        }
    }

    private readonly record struct Page(int Kind, int Size, int Stored, uint? Crc, int Values, int Encoding, int DefinitionEncoding,
        int RepetitionEncoding, int DefinitionBytes, int RepetitionBytes, bool Compressed);

    private Page ReadHeader()
    {
        // Most headers are small, but statistics can make them longer.
        for (int length = 512; ; length *= 8)
        {
            int available = (int)Math.Min(Math.Min(length, Limits.PageHeader), _end - _position);
            if (available <= 0 || _position < 4) throw new InvalidDataException("points outside its data");
            var data = new byte[available];
            _file.Read(_position, data);
            var reader = new ThriftReader(data, available);
            try
            {
                var page = ParseHeader(reader);
                _position += reader.Position;
                return page;
            }
            catch (EndOfStreamException) when (available == length) { }
        }
    }

    private static Page ParseHeader(ThriftReader reader)
    {
        int kind = -1, size = 0, stored = 0, values = 0, encoding = 0, definitionEncoding = 3, repetitionEncoding = 3, definitions = 0, repetitions = 0;
        uint? crc = null;
        bool compressed = true;
        reader.Struct((id, type) =>
        {
            switch (id)
            {
                case 1: kind = reader.Int32(); break;
                case 2: size = reader.Int32(); break;
                case 3: stored = reader.Int32(); break;
                case 4: crc = unchecked((uint)reader.Int32()); break;
                case 5 or 7 or 8 when type == ThriftType.Struct: reader.Struct((part, _) =>
                {
                    switch (id, part)
                    {
                        case (_, 1): values = reader.Int32(); break;
                        case (5 or 7, 2) or (8, 4): encoding = reader.Int32(); break;
                        case (5, 3): definitionEncoding = reader.Int32(); break;
                        case (5, 4): repetitionEncoding = reader.Int32(); break;
                        case (8, 5): definitions = reader.Int32(); break;
                        case (8, 6): repetitions = reader.Int32(); break;
                        case (8, 7): compressed = reader.Boolean(); break;
                        default: return false;
                    }
                    return true;
                }); break;
                default: return false;
            }
            return true;
        });
        return new(kind, size, stored, crc, values, encoding, definitionEncoding, repetitionEncoding, definitions, repetitions, compressed);
    }
}

/// <summary>Limits the pages of all columns together. A file with many columns could otherwise need any amount of memory.</summary>
internal sealed class PageBudget
{
    private readonly Dictionary<ColumnCursor, long> _open = [];
    private long _total, _kept;

    internal void Reserve(ColumnCursor cursor, long size)
    {
        Release(cursor);
        _open[cursor] = size;
        _total += size;
        if (_total > Limits.OpenPages) throw new InvalidDataException($"has pages of more than {Limits.OpenPages >> 20} MiB in one place. Read fewer columns at a time");
    }

    /// <summary>Counts converted dictionary values. Without room they are converted again for each row, which is only slower.</summary>
    internal bool TryKeep(long size)
    {
        if (_kept + size > Limits.KeptValues) return false;
        _kept += size;
        return true;
    }

    internal void Release(ColumnCursor cursor)
    {
        if (_open.Remove(cursor, out long size)) _total -= size;
    }
}

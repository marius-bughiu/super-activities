using System.Buffers.Binary;
using System.IO.Compression;

namespace Super.Data.Activities;

/// <summary>Reads the rows of an Avro object container file. Keeps one block in memory.</summary>
internal sealed class AvroSource : RowSource
{
    private readonly AvroField[] _all;
    /// <summary>Position of each field in the row, or -1 for a field that was not requested.</summary>
    private readonly int[] _targets;
    private readonly ColumnType[] _types;
    private readonly bool[] _asText;
    private readonly string _codec;
    private readonly byte[] _sync = new byte[16];
    private readonly bool _single;

    private long _position;
    private long _left;
    private byte[] _block = [];
    private int _read;
    private int _depth, _parts;

    internal AvroSource(string path, IEnumerable<string>? columns = null, IEnumerable<string>? textColumns = null, CancellationToken cancellation = default)
    {
        File = new(path, cancellation);
        try
        {
            var properties = ReadHeader();
            _codec = properties.TryGetValue("avro.codec", out var codec) ? Cell.ToText(codec) : "null";
            if (_codec is not ("null" or "deflate" or "snappy" or "zstandard")) throw new NotSupportedException("uses a compression that is not supported. Supported are deflate, snappy and zstandard");
            SchemaText = properties.TryGetValue("avro.schema", out var text) ? Cell.ToText(text) : throw new InvalidDataException("has no schema");
            var schema = AvroSchema.Parse(SchemaText);
            // A file can also contain single values, such as a list of strings.
            _single = schema.Kind != AvroKind.Record;
            _all = _single ? [new("value", schema, null)] : schema.Fields;
            var names = _all.Select(field => field.Name).ToArray();
            var selected = Select(names, columns);
            _targets = [.. Enumerable.Range(0, _all.Length).Select(index => Array.IndexOf(selected, index))];
            var wanted = (textColumns ?? []).ToHashSet(StringComparer.Ordinal);
            foreach (var name in wanted)
                if (!names.Contains(name)) throw new ArgumentException($"The file has no column '{name}'. Names are case-sensitive.");
            _asText = [.. names.Select(wanted.Contains)];
            var types = FileTypes.Read(properties.TryGetValue(ParquetMetadata.TypesKey, out var hint) ? Cell.ToText(hint) : null);
            _types = [.. _all.Select(field => field.Schema.Value.Type is { } stored ? types.Restore(field.Name, stored, FileTypes.Avro) : new(ColumnKind.Json))];
            Fields = [.. selected.Select(index => new DataField(names[index], _asText[index] ? new(ColumnKind.String) : _types[index], _all[index].Schema.Nullable))];
        }
        catch (Exception error) when (error.GetType() != typeof(ArgumentException) && FileProblem.Describes(error))
        {
            File.Dispose();
            throw FileProblem.InFile(error);
        }
        catch
        {
            File.Dispose();
            throw;
        }
    }

    /// <summary>Schema of the file as JSON text.</summary>
    internal string SchemaText { get; }

    private Dictionary<string, byte[]> ReadHeader()
    {
        // The size of the header is not stored. Read more until it fits.
        for (int length = 4096; ; length = Math.Min(length * 4, Limits.Metadata))
        {
            int available = (int)Math.Min(length, File.Length);
            if (available < 20) throw new InvalidDataException("is not an Avro file");
            _block = new byte[available];
            File.Read(0, _block);
            if (!_block.AsSpan(0, 4).SequenceEqual("Obj\u0001"u8)) throw new InvalidDataException("is not an Avro file");
            _read = 4;
            try
            {
                var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (long count; (count = BlockCount()) != 0;)
                    for (; count > 0; count--)
                    {
                        string key = Cell.ToText(Sized());
                        result[key] = Sized().ToArray();
                        Limits.Check(result.Count, Limits.SchemaNodes, "properties");
                    }
                Take(16).CopyTo(_sync);
                _position = _read;
                (_block, _read) = ([], 0);
                return result;
            }
            catch (InvalidDataException) when (available == length && length < Limits.Metadata) { }
        }
    }

    private protected override long ReadRow(object?[] row)
    {
        while (_left == 0)
        {
            if (_read != _block.Length) throw new InvalidDataException("has a block with more data than rows");
            if (_position == File.Length) return -1;
            ReadBlock();
        }
        _left--;
        long size = 0;
        for (int i = 0; i < _all.Length; i++)
        {
            int target = _targets[i];
            if (target < 0)
            {
                Walk(_all[i].Schema, null);
                continue;
            }
            object? value;
            try { value = ReadValue(_all[i].Schema, _types[i], _asText[i]); }
            catch (Exception error) when (error is FormatException or OverflowException) { throw FileProblem.InColumn(error, _all[i].Name); }
            row[target] = value;
            size += Bytes(value);
        }
        return size;
    }

    private void ReadBlock()
    {
        var header = new byte[(int)Math.Min(20, File.Length - _position)];
        File.Read(_position, header);
        (_block, _read) = (header, 0);
        long count = Long(), size = Long();
        if (count < 0) throw new InvalidDataException("has a damaged block");
        int stored = Limits.Check(size, Limits.Block, "a block");
        _position += _read;
        var data = new byte[stored];
        File.Read(_position, data);
        Span<byte> sync = stackalloc byte[16];
        File.Read(_position + stored, sync);
        if (!sync.SequenceEqual(_sync)) throw new InvalidDataException("has a block without its end marker. The file is damaged");
        _position += stored + 16;
        (_block, _read, _left) = (Decompress(data), 0, count);
    }

    private byte[] Decompress(byte[] data)
    {
        switch (_codec)
        {
            case "deflate":
                using (var stream = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress)) return Compression.ReadAll(stream, Limits.Block);
            case "zstandard":
                using (var stream = new ZstdSharp.DecompressionStream(new MemoryStream(data))) return Compression.ReadAll(stream, Limits.Block);
            case "snappy":
                var body = data.AsSpan(0, data.Length - 4);
                var result = new byte[Compression.SnappySize(body, Limits.Block)];
                Compression.Unsnappy(body, result);
                if (Crc32.Compute(result) != BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(data.Length - 4))) throw new InvalidDataException("has a block with a wrong checksum");
                return result;
            default: return data;
        }
    }

    private object? ReadValue(AvroSchema schema, ColumnType type, bool asText)
    {
        if (schema.Value is { Type: not null } value)
        {
            if (schema.Kind == AvroKind.Union && Branch(schema).Kind == AvroKind.Null) return null;
            var (bits, bytes) = Primitive(value, out int scale);
            if (value.OwnScale) type = type with { Scale = scale };
            Convert(value, type, ref bits, ref bytes);
            return asText ? TextValue.Format(bits, bytes, type) : Cell.ToObject(bits, bytes, type);
        }
        using var json = new JsonText();
        Walk(schema, json);
        string text = json.Finish();
        return text == "null" ? null : text;
    }

    // Changes a stored value into the form that all formats share.
    private static void Convert(AvroSchema schema, ColumnType type, ref long bits, ref byte[] bytes)
    {
        if (schema.Kind == AvroKind.String && schema.Type!.Kind == ColumnKind.Uuid)
            bytes = System.Convert.FromHexString(((Guid)TextValue.Parse(Cell.ToText(bytes), schema.Type, null)).ToString("N"));
        // A uint64 is a decimal in the file.
        if (type.Kind == ColumnKind.UInt64) bits = unchecked((long)(ulong)Cell.Unscaled(bytes));
    }

    private (long Bits, byte[] Bytes) Primitive(AvroSchema schema, out int scale)
    {
        scale = 0;
        switch (schema.Kind)
        {
            case AvroKind.Boolean: return (Take(1)[0], []);
            case AvroKind.Int: return (checked((int)Long()), []);
            case AvroKind.Long: return (Long(), []);
            case AvroKind.Float: return (BinaryPrimitives.ReadInt32LittleEndian(Take(4)), []);
            case AvroKind.Double: return (BinaryPrimitives.ReadInt64LittleEndian(Take(8)), []);
            case AvroKind.Fixed: return (0, Take(schema.Size).ToArray());
            case AvroKind.Enum: return (0, Cell.Utf8.GetBytes(schema.Symbols[checked((int)Long())]));
            default:
                var bytes = Sized();
                if (!schema.OwnScale) return (0, bytes.ToArray());
                // The value holds its unscaled number as bytes and then its scale.
                int end = _read;
                _read -= bytes.Length;
                var number = Sized().ToArray();
                scale = checked((int)Long());
                if (_read != end || scale is < 0 or > 1000) throw new InvalidDataException("has a damaged big-decimal");
                return (0, number);
        }
    }

    // Reads any value. With a JSON text it writes the value, otherwise it only moves on.
    private void Walk(AvroSchema schema, JsonText? json)
    {
        if (_depth == 0)
        {
            File.Cancellation.ThrowIfCancellationRequested();
            _parts = 0;
        }
        // Records and lists of empty values take no bytes. Also limit those that are skipped.
        if (++_parts > 2 * Limits.Items) throw new InvalidDataException($"has a nested value with more than {Limits.Items} parts");
        if (++_depth > Limits.Depth) throw new InvalidDataException($"has more than {Limits.Depth} nested levels");
        switch (schema.Kind)
        {
            case AvroKind.Null: json?.Null(); break;
            case AvroKind.Union: Walk(Branch(schema), json); break;
            case AvroKind.Record:
                json?.StartObject();
                foreach (var field in schema.Fields)
                {
                    json?.Name(field.Name);
                    Walk(field.Schema, json);
                }
                json?.EndObject();
                break;
            case AvroKind.Array or AvroKind.Map:
                bool map = schema.Kind == AvroKind.Map;
                if (map) json?.StartObject();
                else json?.StartList();
                long total = 0;
                for (long count; (count = BlockCount()) != 0;)
                {
                    // An item can take no bytes, so the size of the block does not limit the number.
                    Limits.Check(total += count, Limits.Items, "items in a nested value");
                    for (; count > 0; count--)
                    {
                        if (map)
                        {
                            string key = Cell.ToText(Sized());
                            json?.Name(key);
                        }
                        Walk(schema.Item!, json);
                    }
                }
                if (map) json?.EndObject();
                else json?.EndList();
                break;
            default:
                var (bits, bytes) = Primitive(schema, out int scale);
                if (json is null) break;
                var type = schema.OwnScale ? schema.Type! with { Scale = scale } : schema.Type!;
                Convert(schema, type, ref bits, ref bytes);
                json.Value(TextValue.Format(bits, bytes, type), type.Kind);
                break;
        }
        _depth--;
    }

    private AvroSchema Branch(AvroSchema union) => Long() is >= 0 and var index && index < union.Branches.Length ? union.Branches[index]
        : throw new InvalidDataException("has a value of an unknown type in a union");

    // Items come in blocks. A negative count is followed by the size of the block.
    private long BlockCount()
    {
        long count = Long();
        if (count >= 0) return count;
        Long();
        return count == long.MinValue ? throw new InvalidDataException("has a damaged block") : -count;
    }

    private ReadOnlySpan<byte> Sized() => Take(Limits.Check(Long(), Limits.Value, "a value"));

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count > _block.Length - _read) throw new InvalidDataException("has a block that ends too early");
        _read += count;
        return _block.AsSpan(_read - count, count);
    }

    private long Long()
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            byte next = Take(1)[0];
            value |= (ulong)(next & 127) << shift;
            if (next < 128) return (long)(value >> 1) ^ -(long)(value & 1);
        }
        throw new InvalidDataException("has a damaged number");
    }
}

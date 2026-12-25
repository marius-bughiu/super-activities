using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Data.Activities;

/// <summary>Writes rows as an Avro object container file. Keeps one block in memory.</summary>
internal sealed class AvroWriter
{
    private const int BlockBytes = 1 << 20;
    private const int BlockRows = 100_000;

    private readonly FileStream _file;
    private readonly DataField[] _fields;
    private readonly AvroField[] _targets;
    /// <summary>Position of the column for each field of the schema, or -1 for a field that gets its default.</summary>
    private readonly int[] _sources;
    private readonly AvroCompression _compression;
    // Marks the end of a block. It only has to differ from the data, so it needs no secret.
    private readonly byte[] _sync = Guid.NewGuid().ToByteArray();
    private readonly MemoryStream _block = new();
    private int _inBlock;

    /// <summary>Starts a file. The fields have the types of the table, or the ones of the given schema.</summary>
    internal AvroWriter(FileStream file, DataField[] fields, string schemaText, AvroCompression compression)
    {
        (_file, _compression) = (file, compression);
        AvroSchema schema;
        try { schema = AvroSchema.Parse(schemaText); }
        catch (Exception error) when (error is FormatException or InvalidDataException) { throw new ArgumentException($"The Avro schema {error.Message.Replace("has a schema that ", "")}."); }
        if (schema.Kind != AvroKind.Record) throw new ArgumentException("The Avro schema must be a record with one field for each column.");
        _targets = schema.Fields;
        var names = fields.Select(field => field.Name).ToArray();
        foreach (var name in names)
            if (!_targets.Any(field => field.Name == name)) throw new ArgumentException($"The Avro schema has no field for the column '{name}'. Names are case-sensitive.");
        _sources = [.. _targets.Select(field => Array.IndexOf(names, field.Name))];
        _fields = [.. _targets.Select((field, index) => new DataField(field.Name, _sources[index] >= 0 && fields[_sources[index]].Type is { } type &&
            FileTypes.Avro(type) == field.Schema.Value.Type ? type : field.Schema.Value.Type ?? new(ColumnKind.Json), field.Schema.Nullable))];
        for (int i = 0; i < _targets.Length; i++)
            if (_sources[i] < 0 && _targets[i].Default is null && !_targets[i].Schema.Nullable)
                throw new ArgumentException($"The field '{_targets[i].Name}' of the Avro schema has no column, no default and does not allow null.");
        WriteHeader(schemaText);
    }

    internal long Rows { get; private set; }

    /// <summary>Creates a schema for the columns of a table.</summary>
    internal static string CreateSchema(DataField[] fields)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("type", "record");
            json.WriteString("name", "Row");
            json.WriteStartArray("fields");
            foreach (var field in fields)
            {
                if (!Regex.IsMatch(field.Name, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
                    throw new ArgumentException($"Avro does not allow the column name '{field.Name}'. Use letters, digits and underscores, and do not start with a digit.");
                json.WriteStartObject();
                json.WriteString("name", field.Name);
                json.WritePropertyName("type");
                if (field.Nullable)
                {
                    json.WriteStartArray();
                    json.WriteStringValue("null");
                }
                WriteType(json, field);
                if (field.Nullable) json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteType(Utf8JsonWriter json, DataField field)
    {
        var type = FileTypes.Avro(field.Type);
        string size = type.Unit switch { TimeUnit.Milliseconds => "millis", TimeUnit.Microseconds => "micros", _ => "nanos" };
        var (name, logical) = type.Kind switch
        {
            ColumnKind.Boolean => ("boolean", ""),
            ColumnKind.Int32 => ("int", ""),
            ColumnKind.Int64 => ("long", ""),
            ColumnKind.Float => ("float", ""),
            ColumnKind.Double => ("double", ""),
            ColumnKind.Decimal => ("bytes", "decimal"),
            ColumnKind.String => ("string", ""),
            ColumnKind.Binary => ("bytes", ""),
            ColumnKind.Uuid => ("string", "uuid"),
            ColumnKind.Date => ("int", "date"),
            ColumnKind.Time when type.Unit == TimeUnit.Nanoseconds => throw new ArgumentException($"Column '{field.Name}' has times with steps of 100 ns. Avro keeps microseconds. Round the values or set the type to string in ColumnTypes."),
            ColumnKind.Time => (type.Unit == TimeUnit.Milliseconds ? "int" : "long", "time-" + size),
            ColumnKind.Timestamp => ("long", "local-timestamp-" + size),
            ColumnKind.TimestampUtc => ("long", "timestamp-" + size),
            _ => throw new ArgumentException($"Column '{field.Name}' has the type json. Set a schema that describes its content.")
        };
        if (logical.Length == 0)
        {
            json.WriteStringValue(name);
            return;
        }
        json.WriteStartObject();
        json.WriteString("type", name);
        json.WriteString("logicalType", logical);
        if (type.Kind == ColumnKind.Decimal)
        {
            json.WriteNumber("precision", type.Precision);
            json.WriteNumber("scale", type.Scale);
        }
        json.WriteEndObject();
    }

    private void WriteHeader(string schema)
    {
        _file.Write("Obj\u0001"u8);
        var properties = new List<(string, string)>
        {
            ("avro.schema", schema),
            ("avro.codec", _compression switch { AvroCompression.Deflate => "deflate", AvroCompression.Snappy => "snappy", AvroCompression.Zstandard => "zstandard", _ => "null" })
        };
        if (FileTypes.Write(_fields, FileTypes.Avro) is { } types) properties.Add((ParquetMetadata.TypesKey, types));
        Long(properties.Count);
        foreach (var (key, value) in properties)
        {
            Sized(Cell.Utf8.GetBytes(key));
            Sized(Cell.Utf8.GetBytes(value));
        }
        Long(0);
        _block.WriteTo(_file);
        _block.SetLength(0);
        _file.Write(_sync);
    }

    internal void Add(IReadOnlyList<object?> row)
    {
        // A failed row must not leave a part in the block. The whole file is discarded then.
        for (int i = 0; i < _targets.Length; i++)
        {
            var schema = _targets[i].Schema;
            try
            {
                if (_sources[i] < 0 && _targets[i].Default is { } missing) Json(missing, schema, isDefault: true);
                else if (_sources[i] < 0 || row[_sources[i]] is null or DBNull) Null(schema);
                else if (schema.Value.Type is not null)
                {
                    if (schema.Kind == AvroKind.Union) Long(Array.IndexOf(schema.Branches, schema.Value));
                    Primitive(Cell.From(row[_sources[i]]!, _fields[i].Type), schema.Value, _fields[i].Type);
                }
                else
                {
                    using var nested = Nested(row[_sources[i]]!);
                    Json(nested.RootElement, schema);
                }
            }
            catch (Exception error) when (error is FormatException or OverflowException or InvalidDataException) { throw ValueProblem.At(error, _fields[i], Rows + 1); }
        }
        Rows++;
        if (++_inBlock == BlockRows || _block.Length >= BlockBytes) EndBlock();
    }

    internal void Finish() => EndBlock();

    private void EndBlock()
    {
        if (_inBlock == 0) return;
        var content = _block.GetBuffer().AsSpan(0, (int)_block.Length);
        Limits.Check(content.Length, Limits.Block, "a block");
        var data = _compression switch
        {
            AvroCompression.Deflate => Compression.Deflate(content),
            AvroCompression.Zstandard => Compression.Zstandard(content),
            AvroCompression.Snappy => WithChecksum(Compression.Snappy(content), content),
            _ => content.ToArray()
        };
        _block.SetLength(0);
        Long(_inBlock);
        Long(data.Length);
        _block.WriteTo(_file);
        _block.SetLength(0);
        _file.Write(data);
        _file.Write(_sync);
        _inBlock = 0;
    }

    private static byte[] WithChecksum(byte[] data, ReadOnlySpan<byte> content)
    {
        Array.Resize(ref data, data.Length + 4);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(data.Length - 4), Crc32.Compute(content));
        return data;
    }

    private void Null(AvroSchema schema)
    {
        if (schema.Kind == AvroKind.Null) return;
        int branch = Array.FindIndex(schema.Branches, one => one.Kind == AvroKind.Null);
        if (branch < 0) throw new FormatException("is empty, but the column does not allow null");
        Long(branch);
    }

    private void Primitive(Cell cell, AvroSchema schema, ColumnType type)
    {
        if (schema.OwnScale) throw new FormatException("has the type big-decimal, which is only supported for reading");
        // A uint64 is a decimal in the file.
        byte[] bytes = type.Kind == ColumnKind.UInt64 ? new System.Numerics.BigInteger(unchecked((ulong)cell.Bits)).ToByteArray(isBigEndian: true) : cell.Bytes;
        Span<byte> buffer = stackalloc byte[8];
        switch (schema.Kind)
        {
            case AvroKind.Boolean: _block.WriteByte((byte)cell.Bits); break;
            case AvroKind.Int or AvroKind.Long: Long(cell.Bits); break;
            case AvroKind.Float:
                BinaryPrimitives.WriteInt32LittleEndian(buffer, (int)cell.Bits);
                _block.Write(buffer[..4]);
                break;
            case AvroKind.Double:
                BinaryPrimitives.WriteInt64LittleEndian(buffer, cell.Bits);
                _block.Write(buffer);
                break;
            case AvroKind.String when type.Kind == ColumnKind.Uuid:
                Sized(Cell.Utf8.GetBytes(Guid.ParseExact(Convert.ToHexString(cell.Bytes), "N").ToString("D")));
                break;
            case AvroKind.Enum:
                int symbol = Array.IndexOf(schema.Symbols, Cell.ToText(cell.Bytes));
                Long(symbol >= 0 ? symbol : throw new FormatException("is not a symbol of the enum in the schema"));
                break;
            case AvroKind.Fixed when schema.Type!.Kind == ColumnKind.Decimal:
                if (bytes.Length > schema.Size) throw new FormatException("does not fit into the fixed size in the schema");
                for (int i = bytes.Length; i < schema.Size; i++) _block.WriteByte(bytes[0] >= 128 ? (byte)255 : (byte)0);
                _block.Write(bytes);
                break;
            case AvroKind.Fixed:
                if (bytes.Length != schema.Size) throw new FormatException("does not have the fixed size in the schema");
                _block.Write(bytes);
                break;
            default: Sized(bytes); break;
        }
    }

    private static JsonDocument Nested(object value)
    {
        try { return JsonDocument.Parse(TextValue.Format(value), new JsonDocumentOptions { MaxDepth = Limits.Depth }); }
        catch (JsonException) { throw new FormatException("is not valid JSON text, which a nested type needs"); }
    }

    // Writes the JSON form that Read Avro returns. Binary values are Base64, except in defaults of a schema.
    private void Json(JsonElement json, AvroSchema schema, bool isDefault = false)
    {
        switch (schema.Kind)
        {
            case AvroKind.Null:
                if (json.ValueKind != JsonValueKind.Null) throw new FormatException("has a value where the schema has null");
                break;
            case AvroKind.Union: Union(json, schema, isDefault); break;
            case AvroKind.Record:
                if (json.ValueKind != JsonValueKind.Object) throw new FormatException("has no JSON object where the schema has a record");
                foreach (var property in json.EnumerateObject())
                    if (!schema.Fields.Any(field => field.Name == property.Name)) throw new FormatException("has a property that the schema does not name");
                foreach (var field in schema.Fields)
                {
                    if (json.TryGetProperty(field.Name, out var value)) Json(value, field.Schema, isDefault);
                    else if (field.Default is { } missing) Json(missing, field.Schema, isDefault: true);
                    else Null(field.Schema);
                }
                break;
            case AvroKind.Array:
                if (json.ValueKind != JsonValueKind.Array) throw new FormatException("has no JSON array where the schema has an array");
                if (json.GetArrayLength() > 0) Long(json.GetArrayLength());
                foreach (var item in json.EnumerateArray()) Json(item, schema.Item!, isDefault);
                Long(0);
                break;
            case AvroKind.Map:
                if (json.ValueKind != JsonValueKind.Object) throw new FormatException("has no JSON object where the schema has a map");
                var entries = json.EnumerateObject().ToArray();
                if (entries.Length > 0) Long(entries.Length);
                foreach (var entry in entries)
                {
                    Sized(Cell.Utf8.GetBytes(entry.Name));
                    Json(entry.Value, schema.Item!, isDefault);
                }
                Long(0);
                break;
            default:
                Primitive(Scalar(json, schema, isDefault), schema, schema.Type!);
                break;
        }
    }

    private static Cell Scalar(JsonElement json, AvroSchema schema, bool isDefault)
    {
        var type = schema.Type!;
        bool text = type.Kind is ColumnKind.String;
        switch (json.ValueKind)
        {
            case JsonValueKind.True or JsonValueKind.False when type.Kind == ColumnKind.Boolean: return new(json.GetBoolean() ? 1 : 0, []);
            // Defaults of dates and times are the stored numbers.
            case JsonValueKind.Number when isDefault && schema.Kind is AvroKind.Int or AvroKind.Long:
                return Cell.From(json.GetRawText(), new(schema.Kind == AvroKind.Int ? ColumnKind.Int32 : ColumnKind.Int64));
            case JsonValueKind.Number when type.Kind is ColumnKind.Int32 or ColumnKind.Int64 or ColumnKind.Float or ColumnKind.Double or ColumnKind.Decimal:
                return Cell.From(json.GetRawText(), type);
            // One character stands for one byte.
            case JsonValueKind.String when isDefault && schema.Kind is AvroKind.Bytes or AvroKind.Fixed:
                string characters = json.GetString()!;
                if (characters.Any(one => one > 255)) throw new FormatException("has a character that is not a byte");
                if (schema.Kind == AvroKind.Fixed && characters.Length != schema.Size) throw new FormatException("does not have the fixed size in the schema");
                return new(0, Encoding.Latin1.GetBytes(characters));
            case JsonValueKind.String when text || type.Kind is not (ColumnKind.Boolean or ColumnKind.Int32 or ColumnKind.Int64):
                return Cell.From(json.GetString()!, type);
            default: throw new FormatException($"has a JSON value that is not a {type}");
        }
    }

    private void Union(JsonElement json, AvroSchema schema, bool isDefault)
    {
        long start = _block.Position;
        FormatException? problem = null;
        for (int i = 0; i < schema.Branches.Length; i++)
        {
            if ((json.ValueKind == JsonValueKind.Null) != (schema.Branches[i].Kind == AvroKind.Null)) continue;
            try
            {
                Long(i);
                Json(json, schema.Branches[i], isDefault);
                return;
            }
            // The next type may fit.
            catch (FormatException error)
            {
                problem = error;
                _block.SetLength(start);
            }
        }
        throw problem ?? new FormatException("does not fit a type of the union in the schema");
    }

    private void Sized(byte[] bytes)
    {
        Limits.Check(bytes.Length, Limits.Value, "a value");
        Long(bytes.Length);
        _block.Write(bytes);
    }

    private void Long(long value) => ThriftWriter.Varint(_block, (ulong)(value << 1 ^ value >> 63));
}

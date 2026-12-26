using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Data.Activities;

internal enum AvroKind { Null, Boolean, Int, Long, Float, Double, Bytes, String, Record, Enum, Array, Map, Union, Fixed }

internal sealed record AvroField(string Name, AvroSchema Schema, JsonElement? Default);

/// <summary>A schema of the Avro 1.12 specification. A named type can contain itself.</summary>
internal sealed class AvroSchema
{
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 64 };

    internal AvroKind Kind { get; private init; }
    internal string Name { get; private init; } = "";
    /// <summary>Column type of a primitive value, including its logical type.</summary>
    internal ColumnType? Type { get; private init; }
    internal int Size { get; private init; }
    internal string[] Symbols { get; private init; } = [];
    internal AvroField[] Fields { get; private set; } = [];
    /// <summary>Item of an array or map.</summary>
    internal AvroSchema? Item { get; private set; }
    internal AvroSchema[] Branches { get; private init; } = [];
    /// <summary>Decimal that stores its scale with each value.</summary>
    internal bool OwnScale { get; private init; }

    /// <summary>The other branch of a union of null and one type, or the schema itself.</summary>
    internal AvroSchema Value => Kind == AvroKind.Union && Branches.Length == 2 && Nullable ? Branches[Branches[0].Kind == AvroKind.Null ? 1 : 0] : this;

    internal bool Nullable => Kind == AvroKind.Null || Kind == AvroKind.Union && Branches.Any(one => one.Kind == AvroKind.Null);

    /// <summary>Reads a schema. The message of an error continues a sentence.</summary>
    internal static AvroSchema Parse(string json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json, Options); }
        catch (JsonException) { throw new FormatException("has a schema that is not valid JSON or has too many levels"); }
        using (document) return new Parser().Read(document.RootElement.Clone(), "");
    }

    private sealed class Parser
    {
        private static readonly Regex Valid = new(@"\A[A-Za-z_][A-Za-z0-9_]*\z");
        // Only the name of a type can contain its namespace.
        private static readonly Regex ValidType = new(@"\A[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*\z");
        private readonly Dictionary<string, AvroSchema> _named = new(StringComparer.Ordinal);
        private int _count;

        internal AvroSchema Read(JsonElement json, string space)
        {
            if (++_count > Limits.SchemaNodes) throw new FormatException($"has a schema with more than {Limits.SchemaNodes} types");
            switch (json.ValueKind)
            {
                case JsonValueKind.String:
                    string name = json.GetString()!;
                    if (Primitive(name) is { } primitive) return primitive;
                    return _named.GetValueOrDefault(Full(name, space)) ?? _named.GetValueOrDefault(name) ?? throw Fail("names an unknown type");
                case JsonValueKind.Array:
                    var branches = json.EnumerateArray().Select(one => Read(one, space)).ToArray();
                    if (branches.Length == 0 || branches.Any(one => one.Kind == AvroKind.Union)) throw Fail("has an invalid union");
                    return new() { Kind = AvroKind.Union, Branches = branches };
                case JsonValueKind.Object: break;
                default: throw Fail("has an invalid type");
            }
            if (!json.TryGetProperty("type", out var type)) throw Fail("has a type without a name");
            // The C# library of Apache Avro puts a fixed type inside its logical type.
            if (type.ValueKind != JsonValueKind.String) return WithLogicalType(Read(type, space), json);
            switch (type.GetString())
            {
                case "record" or "error":
                    var (full, inner) = NameOf(json, space);
                    var record = Register(new() { Kind = AvroKind.Record, Name = full });
                    if (!json.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array) throw Fail("has a record without fields");
                    record.Fields = [.. fields.EnumerateArray().Select(field =>
                    {
                        string name = Text(field, "name");
                        if (!Valid.IsMatch(name) || !field.TryGetProperty("type", out var inside)) throw Fail("has a field without a valid name and type");
                        return new AvroField(name, Read(inside, inner), field.TryGetProperty("default", out var value) ? value : null);
                    })];
                    if (record.Fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != record.Fields.Length) throw Fail("has two fields with the same name");
                    return record;
                case "enum":
                    if (!json.TryGetProperty("symbols", out var symbols) || symbols.ValueKind != JsonValueKind.Array) throw Fail("has an enum without symbols");
                    if (symbols.EnumerateArray().Select(one => one.ToString()).GroupBy(one => one, StringComparer.Ordinal).Any(same => same.Count() > 1))
                        throw Fail("has an enum with the same symbol twice");
                    return Register(new()
                    {
                        Kind = AvroKind.Enum,
                        Name = NameOf(json, space).Full,
                        Type = new(ColumnKind.String),
                        Symbols = [.. symbols.EnumerateArray().Select(one => one.ValueKind == JsonValueKind.String && Valid.IsMatch(one.GetString()!) ? one.GetString()! : throw Fail("has an invalid symbol"))]
                    });
                case "fixed":
                    int size = Number(json, "size", -1);
                    Limits.Check(size, Limits.Value, "a fixed value");
                    return Register(WithLogicalType(new() { Kind = AvroKind.Fixed, Name = NameOf(json, space).Full, Size = size, Type = new(ColumnKind.Binary) }, json));
                case "array" or "map":
                    string part = type.GetString() == "array" ? "items" : "values";
                    if (!json.TryGetProperty(part, out var item)) throw Fail("has an array or map without the type of its items");
                    return new() { Kind = part == "items" ? AvroKind.Array : AvroKind.Map, Item = Read(item, space) };
                default: return WithLogicalType(Read(type, space), json);
            }
        }

        // An unknown logical type, or one that does not fit, is ignored as the specification demands.
        private static AvroSchema WithLogicalType(AvroSchema basis, JsonElement json)
        {
            string logical = Text(json, "logicalType");
            var known = (basis.Kind, logical) switch
            {
                (AvroKind.Bytes, "decimal") => Decimal(json, 1000),
                // The digits that always fit in this many bytes with a sign.
                (AvroKind.Fixed, "decimal") => Decimal(json, (int)Math.Min(1000, Math.Floor((8.0 * basis.Size - 1) * Math.Log10(2)))),
                (AvroKind.Bytes, "big-decimal") => new(ColumnKind.Decimal, Precision: 1),
                (AvroKind.String, "uuid") => new(ColumnKind.Uuid),
                (AvroKind.Fixed, "uuid") when basis.Size == 16 => new(ColumnKind.Uuid),
                (AvroKind.Int, "date") => new(ColumnKind.Date),
                (AvroKind.Int, "time-millis") => new(ColumnKind.Time, TimeUnit.Milliseconds),
                (AvroKind.Long, "time-micros") => new(ColumnKind.Time),
                (AvroKind.Long, "timestamp-millis") => new(ColumnKind.TimestampUtc, TimeUnit.Milliseconds),
                (AvroKind.Long, "timestamp-micros") => new(ColumnKind.TimestampUtc),
                (AvroKind.Long, "timestamp-nanos") => new(ColumnKind.TimestampUtc, TimeUnit.Nanoseconds),
                (AvroKind.Long, "local-timestamp-millis") => new(ColumnKind.Timestamp, TimeUnit.Milliseconds),
                (AvroKind.Long, "local-timestamp-micros") => new(ColumnKind.Timestamp),
                (AvroKind.Long, "local-timestamp-nanos") => new(ColumnKind.Timestamp, TimeUnit.Nanoseconds),
                _ => (ColumnType?)null
            };
            return known is null ? basis : new() { Kind = basis.Kind, Name = basis.Name, Size = basis.Size, Type = known, OwnScale = logical == "big-decimal" };
        }

        private static AvroSchema? Primitive(string name) => name switch
        {
            "null" => new() { Kind = AvroKind.Null },
            "boolean" => new() { Kind = AvroKind.Boolean, Type = new(ColumnKind.Boolean) },
            "int" => new() { Kind = AvroKind.Int, Type = new(ColumnKind.Int32) },
            "long" => new() { Kind = AvroKind.Long, Type = new(ColumnKind.Int64) },
            "float" => new() { Kind = AvroKind.Float, Type = new(ColumnKind.Float) },
            "double" => new() { Kind = AvroKind.Double, Type = new(ColumnKind.Double) },
            "bytes" => new() { Kind = AvroKind.Bytes, Type = new(ColumnKind.Binary) },
            "string" => new() { Kind = AvroKind.String, Type = new(ColumnKind.String) },
            _ => null
        };

        private static ColumnType? Decimal(JsonElement json, int most)
        {
            int precision = Number(json, "precision", 0), scale = Number(json, "scale", 0);
            return precision >= 1 && precision <= most && scale >= 0 && scale <= precision ? new(ColumnKind.Decimal, Precision: precision, Scale: scale) : null;
        }

        private AvroSchema Register(AvroSchema schema) =>
            _named.TryAdd(schema.Name, schema) ? schema : throw Fail("defines a type twice");

        private static (string Full, string Space) NameOf(JsonElement json, string space)
        {
            string name = Text(json, "name");
            if (!ValidType.IsMatch(name)) throw Fail("has a type without a valid name");
            if (json.TryGetProperty("namespace", out var given) && !name.Contains('.')) space = given.ValueKind == JsonValueKind.String ? given.GetString()! : "";
            string full = Full(name, space);
            if (!ValidType.IsMatch(full)) throw Fail("has a type without a valid namespace");
            return (full, full.LastIndexOf('.') is > 0 and var dot ? full[..dot] : "");
        }

        private static string Full(string name, string space) => name.Contains('.') || space.Length == 0 ? name : space + "." + name;

        private static string Text(JsonElement json, string property) =>
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

        private static int Number(JsonElement json, string property, int missing) =>
            json.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : missing;

        private static FormatException Fail(string problem) => new($"has a schema that {problem}");
    }
}

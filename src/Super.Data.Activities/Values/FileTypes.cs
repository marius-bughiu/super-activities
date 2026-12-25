using System.Text.Json;

namespace Super.Data.Activities;

/// <summary>
/// .NET types that a format stores as another type, such as TimeSpan as a number of ticks. The file carries their names in
/// a property that other programs ignore. Reading uses a name only if it agrees with the stored type.
/// </summary>
internal sealed class FileTypes
{
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    /// <summary>Type that a Parquet column stores.</summary>
    internal static ColumnType Parquet(ColumnType type) => type.Kind switch
    {
        ColumnKind.Char => new(ColumnKind.String),
        ColumnKind.UtcDateTime => type with { Kind = ColumnKind.TimestampUtc },
        ColumnKind.Duration => new(ColumnKind.Int64),
        _ => type
    };

    /// <summary>Type that an Avro field stores. Avro has two sizes of whole numbers.</summary>
    internal static ColumnType Avro(ColumnType type) => type.Kind switch
    {
        ColumnKind.Int8 or ColumnKind.Int16 or ColumnKind.UInt8 or ColumnKind.UInt16 => new(ColumnKind.Int32),
        ColumnKind.UInt32 => new(ColumnKind.Int64),
        ColumnKind.UInt64 => new(ColumnKind.Decimal, Precision: 20),
        _ => Parquet(type)
    };

    /// <summary>JSON object with the types that differ from the stored ones, or null.</summary>
    internal static string? Write(IEnumerable<DataField> fields, Func<ColumnType, ColumnType> stored)
    {
        var names = fields.Where(field => stored(field.Type) != field.Type).ToDictionary(field => field.Name, field => field.Type.ToString());
        return names.Count == 0 ? null : JsonSerializer.Serialize(names);
    }

    internal static FileTypes Read(string? json)
    {
        var result = new FileTypes();
        if (json is null) return result;
        try
        {
            foreach (var (name, type) in JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []) result._names[name] = type;
        }
        // Without the names the columns keep their stored types.
        catch (JsonException) { }
        return result;
    }

    internal ColumnType Restore(string column, ColumnType stored, Func<ColumnType, ColumnType> map)
    {
        if (!_names.TryGetValue(column, out var name)) return stored;
        try
        {
            var type = ColumnType.Parse(name, column);
            return map(type) == stored ? type : stored;
        }
        catch (ArgumentException) { return stored; }
    }
}

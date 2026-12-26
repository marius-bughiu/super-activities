using System.Text.Json;
using Super.Extensions;
using static Super.Extensions.TelemetryConventions;

namespace Super.Siem.Activities;

/// <summary>One column of the table in Log Analytics.</summary>
/// <param name="Name">Name of the column and of the property in a request.</param>
/// <param name="Type">Type of the column in a stream declaration.</param>
/// <param name="Field">Field of the record. A star at the end stands for the rest of the name.</param>
internal sealed record SentinelColumn(string Name, string Type, string Field);

/// <summary>Turns finished records into rows, also for the keys of a syslog message. The Azure template creates the table from the same list of columns.</summary>
internal static class SentinelRow
{
    private const string Arguments = ArgumentPrefix + "*", Properties = PropertyPrefix + "*", Others = "*";
    internal static readonly IReadOnlyList<SentinelColumn> Columns = Load();
    private static readonly Dictionary<string, string> Names = Columns.ToDictionary(column => column.Field, column => column.Name, StringComparer.Ordinal);

    private static SentinelColumn[] Load()
    {
        using var list = typeof(SentinelRow).Assembly.GetManifestResourceStream("Sentinel.columns.json")!;
        return JsonSerializer.Deserialize<SentinelColumn[]>(list, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    internal static byte[] Encode(SinkEvent item) => Encode(item.Properties["Record"]);

    internal static byte[] Encode(string json)
    {
        using var record = JsonDocument.Parse(json);
        // Azure ignores a property without a column. Whatever has no column of its own goes to one of these.
        var bags = new Dictionary<string, List<(string Name, JsonElement Value)>>(StringComparer.Ordinal);
        using var result = new MemoryStream();
        using (var row = new Utf8JsonWriter(result))
        {
            row.WriteStartObject();
            foreach (var field in record.RootElement.EnumerateObject())
            {
                if (Names.TryGetValue(field.Name, out var column))
                {
                    row.WritePropertyName(column);
                    field.Value.WriteTo(row);
                }
                else if (field.Name.StartsWith(ArgumentPrefix, StringComparison.Ordinal)) Keep(Arguments, field.Name[ArgumentPrefix.Length..], field.Value);
                else if (field.Name.StartsWith(PropertyPrefix, StringComparison.Ordinal)) Keep(Properties, field.Name[PropertyPrefix.Length..], field.Value);
                else Keep(Others, field.Name, field.Value);
            }
            foreach (var (bag, fields) in bags)
            {
                row.WriteStartObject(Names[bag]);
                foreach (var (name, value) in fields)
                {
                    row.WritePropertyName(name);
                    value.WriteTo(row);
                }
                row.WriteEndObject();
            }
            row.WriteEndObject();
        }
        return result.ToArray();

        void Keep(string bag, string name, JsonElement value)
        {
            if (!bags.TryGetValue(bag, out var fields)) bags[bag] = fields = [];
            fields.Add((name, value));
        }
    }
}

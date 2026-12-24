using System.Globalization;
using System.Text.Json;
using Super.Extensions;
using static Super.Extensions.TelemetryConventions;

namespace Super.Siem.Activities;

/// <summary>One event in the JSON format of the HTTP Event Collector.</summary>
/// <param name="Json">UTF-8 text of the whole event object.</param>
/// <param name="Index">The index it asks for, or null for the default of the token.</param>
internal sealed record HecEvent(byte[] Json, string? Index)
{
    /// <summary>Where the event stands in its batch.</summary>
    internal int Position { get; init; }
}

/// <summary>What one event asks for instead of the operator's settings.</summary>
internal sealed record SplunkTarget(string? Index, string? SourceType)
{
    // The names cannot collide with a field of a record.
    internal const string IndexKey = "Splunk index", SourceTypeKey = "Splunk source type";

    internal bool IsValid => (Index == null || SplunkSettings.ValidIndex(Index)) && (SourceType == null || SplunkSettings.ValidLabel(SourceType));

    internal SinkEvent Apply(SinkEvent item)
    {
        var fields = new Dictionary<string, string>(item.Properties, StringComparer.Ordinal);
        if (Index != null) fields[IndexKey] = Index;
        if (SourceType != null) fields[SourceTypeKey] = SourceType;
        return new(item.Name, fields, item.EventTime);
    }
}

/// <summary>Wraps finished records for the HTTP Event Collector.</summary>
/// <param name="Index">Null leaves the choice to the token.</param>
/// <param name="SourceType">Selects the parsing rules in Splunk.</param>
/// <param name="Source">Names the producer.</param>
/// <param name="Host">Null takes the machine name of the record.</param>
internal sealed record HecEncoder(string? Index, string SourceType, string Source, string? Host)
{
    // Short names for searches. docs/splunk.md publishes them. The first two, vendor_product, dest and src are names of the Splunk CIM.
    private static readonly (string Name, string Key)[] Fields =
    [
        ("user", SecurityRecord.UserName), ("app", ServiceName),
        ("event_id", SecurityRecord.Prefix + "id"), ("event_name", SecurityRecord.Name),
        ("event_outcome", SecurityRecord.Outcome), ("job_key", JobKey)
    ];

    // In the CIM, dest is the machine that an action changes. For an action on another system the Robot is the src.
    private static readonly string[] Remote = ["credential", "asset", "secret", "http", "mail", "database", "ai", "mcp"];

    internal HecEvent Encode(SinkEvent item)
    {
        string text = item.Properties["Record"];
        using var document = JsonDocument.Parse(text);
        var record = document.RootElement;
        string? Value(string key) => record.TryGetProperty(key, out var value) ? value.GetString() : null;

        string? index = item.Properties.GetValueOrDefault(SplunkTarget.IndexKey) ?? Index;
        using var result = new MemoryStream();
        using (var json = new Utf8JsonWriter(result))
        {
            json.WriteStartObject();
            // Splunk documents seconds with three decimals. The record keeps the full precision.
            long milliseconds = (item.EventTime!.Value - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerMillisecond;
            json.WritePropertyName("time");
            json.WriteRawValue(string.Create(CultureInfo.InvariantCulture, $"{milliseconds / 1000}.{milliseconds % 1000:000}"));
            if ((Host ?? Value(HostName)) is { } host) json.WriteString("host", host);
            json.WriteString("source", Source);
            json.WriteString("sourcetype", item.Properties.GetValueOrDefault(SplunkTarget.SourceTypeKey) ?? SourceType);
            if (index != null) json.WriteString("index", index);
            json.WritePropertyName("event");
            json.WriteRawValue(text);
            json.WriteStartObject("fields");
            json.WriteString("vendor_product", "Super Activities");
            if (Value(HostName) is { } machine)
                json.WriteString(Remote.Contains((Value(SecurityRecord.Name) ?? "").Split('.')[0]) ? "src" : "dest", machine);
            foreach (var (name, key) in Fields)
                if (Value(key) is { } value) json.WriteString(name, value);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return new(result.ToArray(), index);
    }
}

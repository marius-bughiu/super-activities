using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Cli.Access;

/// <summary>The fields of one security event that a report needs, whatever file they came from.</summary>
internal sealed partial class EventRecord
{
    private const string Prefix = "io.github.marius_bughiu.super.";
    private const string Argument = "activity.argument.", Property = "property.";
    /// <summary>A mapping can name this field for a column that holds a whole record as JSON.</summary>
    internal const string Record = "record";

    private string? _version, _spareTime;

    internal string? Time { get; private set; }
    internal string? Event { get; private set; }
    internal string? Process { get; private set; }
    internal string? Robot { get; private set; }
    internal string? User { get; private set; }
    internal string? FolderLabel { get; private set; }
    internal string? ClrType { get; private set; }
    internal string? AiServer { get; private set; }
    internal string? AiProvider { get; private set; }
    internal string? AiModel { get; private set; }
    /// <summary>Inputs of the step and properties of a business event, without their prefix.</summary>
    internal List<(string Name, string Value)> Values { get; } = [];

    /// <summary>The short name of a field in the envelope, or null for a column that a report does not need.</summary>
    internal static string? Resolve(string column)
    {
        string name = column.StartsWith(Prefix, StringComparison.Ordinal) ? column[Prefix.Length..] : column;
        return name switch
        {
            "security.time" or "security.event" or "security.version" or "service.name" or "robot.name" or "user.name" or "folder.name"
                or "activity.clr_type" or "ai.server" or "gen_ai.provider.name" or "gen_ai.request.model" or Record => name,
            // Splunk keeps the original line in _raw, and a Log Analytics table for text logs keeps it in RawData.
            "_raw" or "RawData" => Record,
            // The indexed fields of docs/splunk.md.
            "event_name" => "security.event",
            "app" => "service.name",
            "user" => "user.name",
            "_time" => "_time",
            _ => name.StartsWith(Argument, StringComparison.Ordinal) || name.StartsWith(Property, StringComparison.Ordinal) ? name : null
        };
    }

    internal void Set(string field, string value)
    {
        if (value.Length == 0) return;
        switch (field)
        {
            case "security.time": Time = value; break;
            case "_time": _spareTime = value; break;
            case "security.event": Event = value; break;
            case "security.version": _version = value; break;
            case "service.name": Process = value; break;
            case "robot.name": Robot = value; break;
            case "user.name": User = value; break;
            case "folder.name": FolderLabel = value; break;
            case "activity.clr_type": ClrType = value; break;
            case "ai.server": AiServer = value; break;
            case "gen_ai.provider.name": AiProvider = value; break;
            case "gen_ai.request.model": AiModel = value; break;
            default: Values.Add((field[(field.StartsWith(Argument, StringComparison.Ordinal) ? Argument : Property).Length..], value)); break;
        }
    }

    /// <summary>Whether an event shows what an account did. Runs, policies, business events, faults and AI totals only show that it worked.</summary>
    internal static bool IsAction(string kind) =>
        !kind.StartsWith("run.", StringComparison.Ordinal) && !kind.StartsWith("policy.", StringComparison.Ordinal) &&
        kind is not ("business" or "activity.fault" or "ai.budget" or "ai.usage");

    /// <summary>Whether no process of a robot reports its work with this event.</summary>
    internal static bool IsIgnored(string kind) => kind is "test" or "job.provenance" ||
        kind.StartsWith("agent.", StringComparison.Ordinal) || kind.StartsWith("orchestrator.", StringComparison.Ordinal) ||
        // An audit trail keeps records about its own chain.
        kind.StartsWith("audit.", StringComparison.Ordinal);

    /// <summary>Reads a record that is a JSON object. Fields of later versions are ignored.</summary>
    internal static EventRecord? Parse(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return null;
        var record = new EventRecord();
        foreach (var property in json.EnumerateObject())
            if (property.Value.ValueKind == JsonValueKind.String && Resolve(property.Name) is { } field and not Record)
                record.Set(field, property.Value.GetString()!);
        return record;
    }

    internal static EventRecord? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return Parse(document.RootElement);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>When the action happened, or null if this is no event of a supported version.</summary>
    internal DateTime? Validate()
    {
        // Every 1.x version only adds fields. A result of a query can lack the version.
        if (_version != null && !_version.StartsWith("1.", StringComparison.Ordinal) || Event is not { Length: <= 64 } name || !EventName().IsMatch(name))
            return null;
        string? time = Time ?? _spareTime;
        // A time without a zone would silently move events into another day.
        return time != null && ZonedTime().IsMatch(time) && DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.UtcDateTime : null;
    }

    [GeneratedRegex(@"\A[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*\z")]
    private static partial Regex EventName();
    [GeneratedRegex(@"\A\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:?\d{2})\z")]
    internal static partial Regex ZonedTime();
}

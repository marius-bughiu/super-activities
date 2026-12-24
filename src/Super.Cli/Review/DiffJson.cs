using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Cli.Xaml;

namespace Super.Cli.Review;

/// <summary>Writes a report in the format of docs/diff.schema.json.</summary>
internal static class DiffJson
{
    private const int MaxText = 20_000;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, NewLine = "\n" };

    internal static string Write(DiffReport report) => new JsonObject
    {
        ["schemaVersion"] = 1,
        ["base"] = Text(report.Base),
        ["head"] = Text(report.Head),
        ["complete"] = report.Skipped.Count == 0,
        ["files"] = Array(report.Files, file =>
        {
            var item = new JsonObject { ["path"] = Text(file.Path), ["kind"] = Camel(file.Kind), ["status"] = Camel(file.Status) };
            if (file.OldPath != null) item["oldPath"] = Text(file.OldPath);
            if (file.Count is { } count) item["count"] = count;
            item["changes"] = Array(file.Changes, Entry);
            return item;
        }),
        ["layoutOnly"] = Array(report.Unchanged, Text),
        ["notCompared"] = Array(report.Skipped, file => new JsonObject
        {
            ["path"] = Text(file.Path), ["version"] = file.Before ? "base" : "head", ["reason"] = file.Reason
        })
    }.ToJsonString(Options) + "\n";

    private static JsonObject Entry(ItemChange change)
    {
        var item = new JsonObject { ["change"] = Camel(change.Kind), ["item"] = Camel(change.Item) };
        if (change.Name is { } name) item["name"] = Text(name);
        if (change.OldName is { } old) item["oldName"] = Text(old);
        if (change.Type is { Length: > 0 } type) item["type"] = Text(type);
        if (change.IdRef is { } id) item["idRef"] = Text(id);
        if (change.OldIdRef is { } before) item["oldIdRef"] = Text(before);
        if (change.Line is { } line) item["line"] = line;
        if (change.OldLine is { } oldLine) item["oldLine"] = oldLine;
        if (change.Container.Count > 0) item["container"] = Array(change.Container, Text);
        if (change.OldContainer.Count > 0) item["oldContainer"] = Array(change.OldContainer, Text);
        if (change.Properties.Count > 0)
            item["properties"] = Array(change.Properties, property => new JsonObject
            {
                ["name"] = Text(property.Name), ["before"] = Value(property, property.Before), ["after"] = Value(property, property.After)
            });
        return item;
    }

    private static JsonObject? Value(PropertyChange property, XamlValue? value)
    {
        if (value == null) return null;
        string kind = value is XamlText known ? known.Kind switch
        {
            TextKind.VisualBasic => "visualBasic", TextKind.CSharp => "csharp", var other => Camel(other)
        } : value is XamlReference ? "step" : "object";
        var item = new JsonObject { ["kind"] = kind };
        if (SafeText.Secret(property, value) is { } secret)
        {
            item["hidden"] = secret;
            return item;
        }
        string text = value is XamlText { Kind: not TextKind.Null } content ? content.Text : value is XamlReference reference ? reference.Label : "";
        if (kind == "null" || kind == "object") return item;
        item["text"] = text.Length > MaxText ? SafeText.Cut(text, 0, MaxText) : text;
        if (text.Length > MaxText) item["length"] = text.Length;
        return item;
    }

    // The JSON encoder escapes control characters, so only secrets need care here.
    private static JsonNode Text(string text) => SafeText.Secret(text) is { } secret ? $"(hidden: {secret})" : SafeText.Cut(text, 0, MaxText);
    private static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> convert) => new([.. items.Select(convert)]);
    private static string Camel<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}

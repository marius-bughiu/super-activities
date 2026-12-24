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
            item["properties"] = Array(change.Properties, Property);
        return item;
    }

    private static JsonObject Property(PropertyChange property)
    {
        var (before, after) = (Value(property, property.Before), Value(property, property.After));
        bool more = Shorten("text", "length") | Shorten("canonical", null);
        var result = new JsonObject { ["name"] = Text(property.Name), ["before"] = before, ["after"] = after };
        if (more) result["moreDifferences"] = true;
        return result;

        // Two long texts can have the same start. Show the place where they differ, as the other formats do.
        bool Shorten(string name, string? length)
        {
            var (old, now, rest) = SafeText.Excerpt((string?)before?[name] ?? "", (string?)after?[name] ?? "", MaxText);
            foreach (var (item, text) in new[] { (before, old), (after, now) })
                if ((string?)item?[name] is { } full && full.Length > MaxText)
                {
                    item[name] = text;
                    if (length != null) item[length] = full.Length;
                }
            return rest && before?[name] != null && after?[name] != null;
        }
    }

    private static JsonObject? Value(PropertyChange property, XamlValue? value)
    {
        if (value == null) return null;
        string kind = value is XamlText known ? known.Kind switch
        {
            TextKind.VisualBasic => "visualBasic", TextKind.CSharp => "csharp", var other => Camel(other)
        } : value is XamlReference ? "reference" : "object";
        var item = new JsonObject { ["kind"] = kind };
        if (SafeText.Secret(property, value) is { } secret)
        {
            item["hidden"] = secret;
            return item;
        }
        string text = value is XamlText { Kind: not TextKind.Null } content ? content.Text : value is XamlReference reference ? reference.Label : "";
        if (kind == "null" || kind == "object") return item;
        item["text"] = text;
        // Two types can have the same short name, one prefix can stand for two namespaces, and two steps can have one name.
        if (value is XamlText { Kind: TextKind.Type or TextKind.Markup } name && name.Canonical != name.Text) item["canonical"] = SafeText.Whole(name.Canonical);
        if (value is XamlReference { Target: { } target })
        {
            item["line"] = target.Line;
            if (target.IdRef is { } id) item["idRef"] = Text(id);
        }
        return item;
    }

    // The JSON encoder escapes control characters, so only secrets need care here.
    private static JsonNode Text(string text) => SafeText.Cut(SafeText.Whole(text), 0, MaxText);
    private static JsonArray Array<T>(IEnumerable<T> items, Func<T, JsonNode?> convert) => new([.. items.Select(convert)]);
    private static string Camel<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}

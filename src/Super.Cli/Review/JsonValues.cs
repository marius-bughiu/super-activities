using System.Text.Json;
using Super.Cli.Xaml;
using Super.Shared;

namespace Super.Cli.Review;

/// <summary>Reads JSON into the values that the comparison uses for XAML.</summary>
internal static class JsonValues
{
    private static readonly XamlTypeName Json = new("object", "object"), List = new("list", "list");

    internal static XamlObject Read(string text)
    {
        using var document = JsonDocument.Parse(text, ManifestEntries.Options with { AllowDuplicateProperties = false });
        return document.RootElement.ValueKind == JsonValueKind.Object ? Object(document.RootElement) : throw new InvalidDataException("Expected a JSON object.");
    }

    /// <summary>The object in a property, or null for any other value.</summary>
    internal static XamlObject? ObjectIn(XamlObject parent, string name) => parent.Member(name) is { Items: [XamlObject value] } && value.Type == Json ? value : null;

    internal static XamlObject NewObject() => new(Json);

    private static XamlObject Object(JsonElement element)
    {
        var result = NewObject();
        foreach (var property in element.EnumerateObject()) result.Add(property.Name, property.Name).Items.Add(Value(property.Value));
        return result;
    }

    private static XamlValue Value(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object: return Object(element);
            case JsonValueKind.Array:
                // The list is a value too. Without it an empty list would be nothing, and a list with one text would be this text.
                var list = new XamlObject(List);
                var items = list.Add(XamlObject.Content, "", isDictionary: true).Items;
                foreach (var value in element.EnumerateArray().Select(Value))
                {
                    // Entry points and test cases belong to a file. Their order has no effect.
                    if (value is XamlObject item) item.Key = item.Text("filePath") ?? item.Text("fileName");
                    items.Add(value);
                }
                return list;
            case JsonValueKind.Null: return new XamlText(TextKind.Null, "");
            case JsonValueKind.String: return new XamlText(TextKind.Literal, element.GetString()!, new("string", "string"));
            default:
                string type = element.ValueKind == JsonValueKind.Number ? "number" : "boolean";
                return new XamlText(TextKind.Literal, element.GetRawText(), new(type, type));
        }
    }
}

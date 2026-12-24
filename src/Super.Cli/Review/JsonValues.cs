using System.Text.Json;
using Super.Cli.Xaml;
using Super.Shared;

namespace Super.Cli.Review;

/// <summary>Reads JSON into the values that the comparison uses for XAML.</summary>
internal static class JsonValues
{
    private static readonly XamlTypeName Json = new("json", "object"), List = new("json list", "list");

    internal static XamlObject Read(string text)
    {
        using var document = JsonDocument.Parse(text, ManifestEntries.Options with { AllowDuplicateProperties = false });
        return document.RootElement.ValueKind == JsonValueKind.Object ? Object(document.RootElement) : throw new InvalidDataException("Expected a JSON object.");
    }

    private static XamlObject Object(JsonElement element)
    {
        var result = new XamlObject(Json);
        foreach (var property in element.EnumerateObject())
        {
            var member = result.Add(property.Name, property.Name);
            if (property.Value.ValueKind == JsonValueKind.Array) Fill(member, property.Value);
            else member.Items.Add(Value(property.Value));
        }
        return result;
    }

    private static void Fill(XamlMember member, JsonElement array)
    {
        foreach (var element in array.EnumerateArray())
        {
            var value = Value(element);
            // Entry points and test cases belong to a file. Their order has no effect.
            if (value is XamlObject item) item.Key = item.Text("filePath") ?? item.Text("fileName");
            member.Items.Add(value);
        }
    }

    private static XamlValue Value(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object: return Object(element);
            case JsonValueKind.Array:
                var list = new XamlObject(List);
                Fill(list.Add(XamlObject.Content, "items"), element);
                return list;
            case JsonValueKind.Null: return new XamlText(TextKind.Null, "");
            case JsonValueKind.String: return new XamlText(TextKind.Literal, element.GetString()!, new("json string", "string"));
            default:
                string type = element.ValueKind == JsonValueKind.Number ? "number" : "boolean";
                return new XamlText(TextKind.Literal, element.GetRawText(), new("json " + type, type));
        }
    }
}

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Super.Cli.Provenance;

/// <summary>One entry of the file. The hash names the content that the agent wrote and that the reviewer saw.</summary>
internal sealed record ProvenanceEntry(string Path, EntryKind Kind, string Sha256, string Agent, string? Model, string? Reviewer, string? Reviewed);

/// <summary>Reads .super/provenance.json. The format is docs/provenance.schema.json.</summary>
internal static class ProvenanceFile
{
    internal const string Path = ".super/provenance.json";
    internal const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxName = 200, MaxPath = 4096;

    /// <summary>A wrong value stops the check. An unknown property does not, because a later version 1 can add one.</summary>
    internal static HashSet<ProvenanceEntry> Parse(byte[] content)
    {
        try
        {
            var text = content.AsMemory(content.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0);
            using var json = JsonDocument.Parse(text, new() { AllowDuplicateProperties = false, MaxDepth = 16 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid("must be a JSON object");
            if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 1)
                throw Invalid("must have \"version\": 1. This super knows no other version");
            if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) throw Invalid("must have a list named files");
            var entries = new HashSet<ProvenanceEntry>();
            int index = 0;
            foreach (var item in files.EnumerateArray())
            {
                string place = $"files[{index++}]";
                if (item.ValueKind != JsonValueKind.Object) throw Invalid($"has no object at {place}");
                string? Text(string name, bool required, Predicate<string> valid)
                {
                    if (!item.TryGetProperty(name, out var value)) return required ? throw Invalid($"needs {place}.{name}") : null;
                    return value.ValueKind == JsonValueKind.String && value.GetString() is { } found && valid(found) ? found : throw Invalid($"has an invalid value at {place}.{name}");
                }
                static bool Name(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= MaxName;
                entries.Add(new(Text("path", true, value => !string.IsNullOrWhiteSpace(value) && value.Length <= MaxPath)!,
                    Text("kind", false, value => value is "file" or "link" or "submodule") switch { "link" => EntryKind.Link, "submodule" => EntryKind.Submodule, _ => EntryKind.File },
                    Text("sha256", true, value => value.Length == 64 && value.All(char.IsAsciiHexDigitLower))!,
                    Text("agent", true, Name)!, Text("model", false, Name), Text("reviewer", false, Name),
                    Text("reviewed", false, value => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))));
            }
            return entries;
        }
        catch (JsonException error) { throw Invalid($"is no valid JSON near line {error.LineNumber + 1}"); }
        catch (InvalidOperationException) { throw Invalid("has text that is not valid Unicode"); }

        static InvalidDataException Invalid(string problem) => new($"{Path} {problem}. Compare it with docs/provenance.schema.json.");
    }
}

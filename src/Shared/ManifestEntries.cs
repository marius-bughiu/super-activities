using System.Text.Json;

namespace Super.Shared;

// Both the analyzer and the CLI must include Studio test cases, even when
// the project-level analyzer callback supplies an empty list of entries.
internal static class ManifestEntries
{
    internal static JsonDocumentOptions Options => new()
    {
        AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
    };

    internal static JsonElement Property(JsonElement owner, string key) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(key, out var value) ? value : default;

    internal static string? Text(JsonElement owner, string key) =>
        Property(owner, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    internal static IEnumerable<string?> Workflows(JsonElement root)
    {
        if (Property(root, "entryPoints") is { ValueKind: JsonValueKind.Array } entries)
            foreach (var entry in entries.EnumerateArray()) yield return Text(entry, "filePath");
        foreach (string? test in TestCases(root)) yield return test;
    }

    internal static IEnumerable<string?> TestCases(JsonElement root)
    {
        var design = Property(root, "designOptions");
        if (Property(design, "fileInfoCollection") is { ValueKind: JsonValueKind.Array } cases)
        {
            foreach (var item in cases.EnumerateArray())
            {
                if (Text(item, "templateType") != null) continue;
                if (!string.IsNullOrWhiteSpace(Text(item, "testCaseId")))
                    yield return Text(item, "fileName");
            }
        }
    }

    internal static string Relative(string? path, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var normalized = path.Replace('\\', '/');
        if (!string.IsNullOrEmpty(directory))
        {
            var prefix = directory.Replace('\\', '/').TrimEnd('/') + "/";
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) normalized = normalized[prefix.Length..];
        }
        if (normalized.StartsWith('/') || normalized.Contains(':')) return "";

        var parts = new List<string>();
        foreach (var part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part != "..") parts.Add(part);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else return "";
        }
        return string.Join('/', parts);
    }
}

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Super.Shared.ManifestEntries;

namespace Super.Cli;

internal sealed record ProjectManifest(bool Library, string[] Entries, string? Extensions, string? AppInsights)
{
    internal const string Package = "M.Super.Extensions";
    internal const string AppInsightsPackage = "M.Super.AppInsights.Activities";
    internal bool IsWindowsLegacy { get; private init; }
    /// <summary>The entries that are test cases. Studio does not publish them.</summary>
    internal string[] Tests { get; private init; } = [];
    private const string Dependencies = "dependencies";

    internal static ProjectManifest Parse(string text)
    {
        using var manifest = JsonDocument.Parse(text, Super.Shared.ManifestEntries.Options with { AllowDuplicateProperties = false });
        var root = manifest.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected a project.json object.");
        var design = Property(root, "designOptions");
        if (string.Equals(Text(design, "outputType"), "Library", StringComparison.OrdinalIgnoreCase))
            return new(true, [], null, null);
        if (Property(root, "entryPoints").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array) ||
            Property(design, "fileInfoCollection").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array))
            throw new InvalidDataException("Expected an array of entry points or test cases.");

        var entries = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? path)
        {
            var relative = Relative(path);
            if (relative.Length == 0 || relative.Any(char.IsControl) ||
                relative.Split('/').Any(segment => segment.TrimEnd(' ', '.').Length != segment.Length ||
                    segment.Equals(".git", StringComparison.OrdinalIgnoreCase)) ||
                !(relative.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
                  relative.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("An entry point must be a relative XAML or C# path inside the project.");
            entries.Add(relative);
        }

        if (Property(root, "main").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            Add(Text(root, "main"));
        foreach (var name in Workflows(root)) Add(name);
        if (entries.Count == 0) throw new InvalidDataException("No entry points or test cases found in project.json.");
        if (entries.Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
            throw new InvalidDataException("Ambiguous casing in entry point paths.");

        var packages = Property(root, Dependencies);
        if (packages.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
            throw new InvalidDataException("Expected a project dependencies object.");

        string? Dependency(string id)
        {
            if (packages.ValueKind == JsonValueKind.Undefined) return null;
            string? version = null;
            foreach (var property in packages.EnumerateObject())
            {
                if (!property.Name.Equals(id, StringComparison.OrdinalIgnoreCase)) continue;
                if (version != null || property.Value.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(version = property.Value.GetString()))
                    throw new InvalidDataException($"Invalid or ambiguous {id} dependency.");
            }
            return version;
        }

        return new(false, entries.Order(StringComparer.Ordinal).ToArray(), Dependency(Package), Dependency(AppInsightsPackage))
        {
            IsWindowsLegacy = string.Equals(Text(root, "targetFramework")?.Trim(), "Legacy", StringComparison.OrdinalIgnoreCase),
            Tests = TestCases(root).Select(test => Relative(test)).ToArray()
        };
    }

    // Match --version against both bare versions and Studio's [version] pins. Never infer a version from a range.
    internal static string? ExactVersion(string? dependency)
    {
        if (dependency is ['[', .. var pin, ']']) dependency = pin;
        return dependency != null && ValidVersion(dependency) ? dependency : null;
    }

    internal static bool ValidVersion(string version)
    {
        if (version.Length > 128 || !Regex.IsMatch(version,
            @"\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)) return false;
        var parts = version.Split('-', 2);
        if (!Version.TryParse(parts[0], out _)) return false;
        // SemVer also disallows leading zeroes on numeric prerelease identifiers.
        return parts.Length == 1 || parts[1].Split('.').All(part =>
            part.Length == 1 || part[0] != '0' || !part.All(char.IsAsciiDigit));
    }

    // Locate the insertion with a token reader. Do not serialize the project back
    // through a DTO that would erase unknown properties, comments or formatting.
    internal string WithDependency(string text, string? version)
    {
        if (Extensions != null) return text;
        if (version == null || !ValidVersion(version))
            throw new InvalidDataException("Supply --version with the M.Super.Extensions version available on your feed.");
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        reader.Read();
        bool found = false;
        int offset = (int)reader.BytesConsumed;
        bool populated = reader.Read() && reader.TokenType != JsonTokenType.EndObject;
        while (reader.TokenType == JsonTokenType.PropertyName)
        {
            found = reader.ValueTextEquals(Dependencies);
            reader.Read();
            if (found)
            {
                offset = (int)reader.BytesConsumed;
                populated = reader.Read() && reader.TokenType != JsonTokenType.EndObject;
                break;
            }
            reader.Skip();
            reader.Read();
        }
        var index = Encoding.UTF8.GetCharCount(bytes.AsSpan(0, offset));
        var entry = $"\"{Package}\": \"[{version}]\"";
        if (!found) entry = "\"dependencies\": {" + entry + "}";
        int end = index;
        while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
        var space = text[index..end];
        var prefix = space.Contains('\n') ? space + (populated ? "" : "  ") : "";
        return text.Insert(index, prefix + entry + (populated ? "," : ""));
    }
}

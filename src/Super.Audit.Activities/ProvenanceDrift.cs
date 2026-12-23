using System.Text;
using System.Text.Json;

namespace Super.Audit.Activities;

// Compare the managed files emitted by super sbom with a snapshot of loaded assemblies.
// A removed name has not been observed yet. Packaged tools and unused libraries may never load.
internal sealed record ProvenanceDrift(string[] Added, string[] Removed, string[] Changed)
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static ProvenanceDrift Compare(string expectedJson, IEnumerable<LoadedAssembly> loaded)
    {
        var expected = Read(expectedJson);
        var seen = new HashSet<string>(Names);
        var changed = new HashSet<string>(Names);
        foreach (var assembly in loaded)
        {
            seen.Add(assembly.Name);
            // A second load with different bytes must not be hidden by an earlier match.
            if (expected.TryGetValue(assembly.Name, out var variants) &&
                !variants.Contains((assembly.Version, assembly.Sha256?.ToUpperInvariant() ?? "")))
                changed.Add(assembly.Name);
        }

        static string[] Sorted(IEnumerable<string> names) => names.OrderBy(n => n, Names).ToArray();
        return new(Sorted(seen.Where(n => !expected.ContainsKey(n))),
            Sorted(expected.Keys.Where(n => !seen.Contains(n))), Sorted(expected.Keys.Where(changed.Contains)));
    }

    // Packages can carry different builds for the same simple name, even at the same version.
    // Keep distinct (version, SHA-256) pairs across all packages and target frameworks.
    private static Dictionary<string, HashSet<(string Version, string Hash)>> Read(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxBytes || Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw Invalid();

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            CheckFields(root);
            bool spdx = root.TryGetProperty("spdxVersion", out _);
            if (spdx == root.TryGetProperty("bomFormat", out _)) throw Invalid();
            if (spdx ? Text(root, "spdxVersion") != "SPDX-2.3" :
                Text(root, "bomFormat") != "CycloneDX" || Text(root, "specVersion") is not ("1.6" or "1.7"))
                throw Invalid();

            var expected = new Dictionary<string, HashSet<(string, string)>>(Names);
            foreach (var file in root.GetProperty(spdx ? "files" : "components").EnumerateArray())
            {
                CheckFields(file);
                if (!spdx && Text(file, "type") != "file") continue;
                var (name, version) = spdx ? SpdxIdentity(file) :
                    (Text(file, "name"), file.TryGetProperty("version", out _) ? Text(file, "version") : null);
                var hash = Digest(file, spdx);
                if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || name.Any(char.IsControl) ||
                    name.IndexOfAny(['/', '\\', ':']) >= 0) throw Invalid();

                // For native or unidentified files the CLI emits the full filename and no version.
                if (version == null && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                if (version == null || !Version.TryParse(version, out var parsed) || parsed.Revision < 0 ||
                    parsed.ToString() != version) throw Invalid();

                if (!expected.TryGetValue(name, out var variants)) expected.Add(name, variants = []);
                variants.Add((version, hash));
            }
            return expected;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            // Parser messages and inner exceptions may contain private input.
            throw Invalid();
        }
    }

    private static (string Name, string? Version) SpdxIdentity(JsonElement file)
    {
        const string assembly = "super:assembly=", version = "super:version=";
        var lines = Text(file, "comment").Split('\n', 3);
        if (lines.Length > 2 || !lines[0].StartsWith(assembly, StringComparison.Ordinal) ||
            (lines.Length == 2 && !lines[1].StartsWith(version, StringComparison.Ordinal))) throw Invalid();
        return (lines[0][assembly.Length..], lines.Length == 2 ? lines[1][version.Length..] : null);
    }

    private static string Digest(JsonElement file, bool spdx)
    {
        string? value = null;
        foreach (var hash in file.GetProperty(spdx ? "checksums" : "hashes").EnumerateArray())
        {
            CheckFields(hash);
            if (Text(hash, spdx ? "algorithm" : "alg") != (spdx ? "SHA256" : "SHA-256")) continue;
            if (value != null) throw Invalid();
            value = Text(hash, spdx ? "checksumValue" : "content");
        }
        if (value is not { Length: 64 } || !value.All(Uri.IsHexDigit)) throw Invalid();
        return value.ToUpperInvariant();
    }

    private static string Text(JsonElement item, string key) =>
        item.GetProperty(key).GetString() ?? throw Invalid();

    // JsonElement.GetProperty silently selects the last duplicate.
    private static void CheckFields(JsonElement item)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in item.EnumerateObject())
            if (!fields.Add(field.Name)) throw Invalid();
    }

    private static FormatException Invalid() =>
        new("Expected a Super CLI CycloneDX 1.6, CycloneDX 1.7 or SPDX 2.3 JSON report up to 8 MiB.");
}

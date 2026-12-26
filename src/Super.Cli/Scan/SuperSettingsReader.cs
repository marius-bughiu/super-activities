using System.Text.RegularExpressions;
using System.Text.Json;
using Super.Cli.Review;
using Super.Cli.Xaml;
using Super.Shared;

namespace Super.Cli.Scan;

/// <summary>
/// The Super settings that Studio saved in .settings, as one flat object per configuration. Every Super package registers its
/// project settings under this prefix, so a new setting needs no change here.
/// </summary>
internal static partial class SuperSettingsReader
{
    internal const string Folder = ".settings", Prefix = "Super.";
    private static readonly SecretScanner Scanner = new();

    internal static IEnumerable<SuperSetting> Read(string path, string text)
    {
        // .settings/Release/settings-<hash>.json
        string configuration = path[(Folder.Length + 1)..].Split('/') is [var name, _, ..] ? ScanText.Clean(name) : "";
        using var document = JsonDocument.Parse(text, ManifestEntries.Options);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        return document.RootElement.EnumerateObject().Where(setting => setting.Name.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(setting => new SuperSetting(configuration, ScanText.Clean(setting.Name),
                Value(setting.Name, setting.Value.ValueKind == JsonValueKind.String ? setting.Value.GetString()! : setting.Value.GetRawText()))).ToArray();
    }

    // A missing value is only a nuisance. So a value counts as private until its shape says something else.
    internal static string? Value(string key, string value)
    {
        value = value.Trim();
        if (value.Length == 0 || bool.TryParse(value, out _)) return value;
        if (Private().IsMatch(key) || Scanner.IsCredentialName(key) || SafeText.Secret(value, TextKind.Literal, key) != null) return null;
        if (value.Contains("://", StringComparison.Ordinal))
        {
            var hosts = new HostReader();
            hosts.Add(value, null);
            return hosts.Hosts is [var host] && !host.Host.EndsWith(HostReader.Hidden, StringComparison.Ordinal) ? host.Host : null;
        }
        return Words().IsMatch(value) && !Random().IsMatch(value) ? ScanText.Clean(value) : null;
    }

    [GeneratedRegex("(?:Key|Secret|Password|Token|Headers|ConnectionString|Credentials?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Private();

    // Numbers, enumeration values, and lists of names and types.
    [GeneratedRegex(@"\A[\w.,;: *+-]{1,200}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"(?=[\w-]*[0-9])(?=[\w-]*[A-Za-z])[\w-]{16,}", RegexOptions.CultureInvariant)]
    private static partial Regex Random();
}

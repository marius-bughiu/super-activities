using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

#pragma warning disable SUPEREXP001
internal sealed class RedactionSettings
{
    internal static readonly RedactionSettings Default = new();
    internal static readonly RedactionSettings Blocked = new() { Id = "invalid", Mode = "blocked", AllowListOnly = true };
    internal string Id { get; private set; } = "super-v1";
    internal string Mode { get; private set; } = "mask";
    internal bool AllowListOnly { get; private set; }
    internal HashSet<string> Properties { get; } = new(StringComparer.Ordinal);
    internal RedactionDetectors Detectors { get; private set; } = RedactionDetectors.Default;
    internal ConfigurationValue? Credential { get; private set; }

    internal static bool IsAsset(string text) => text.Trim().StartsWith("asset:", StringComparison.OrdinalIgnoreCase)
        && text.Trim().Length > 6;

    internal static string Validate(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || IsAsset(json)) return string.Empty;
        try { Parse(json); return string.Empty; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return "Enter a valid redaction policy object or asset:Name.";
        }
    }

    internal static RedactionSettings Read(IActivitiesSettingsReader settings)
    {
        try
        {
            if (!settings.TryGetValue(SuperExtensionsSettingKeys.RedactionPolicy, out string json) ||
                string.IsNullOrWhiteSpace(json)) return Default;
            var policy = Parse(json);
            if (policy.Mode == "hmac")
            {
                var key = (settings as IConfigurationResolver)?.Resolve(SuperExtensionsSettingKeys.RedactionHmacKey, secret: true);
                if (key?.Source != ConfigurationSource.Asset) throw new FormatException();
                Span<byte> bytes = stackalloc byte[32];
                try
                {
                    if (!Convert.TryFromBase64String(key.GetValue(), bytes, out int size) || size != bytes.Length)
                        throw new FormatException();
                }
                finally { CryptographicOperations.ZeroMemory(bytes); }
                policy.Credential = key;
            }
            return policy;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Never report policy text, regex parse errors, key material or asset names.
            (settings as RunConfiguration)?.RejectRedaction();
            return Blocked;
        }
    }

    private static RedactionSettings Parse(string json)
    {
        if (json.Length > 16_384) throw new FormatException();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
        var result = new RedactionSettings();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in doc.RootElement.EnumerateObject())
        {
            if (!seen.Add(field.Name)) throw new FormatException();
            var value = field.Value;
            switch (field.Name)
            {
                case "id":
                    if (value.GetString() is not { } id ||
                        !Regex.IsMatch(id, @"\A[A-Za-z][A-Za-z0-9._-]{0,62}\z")) throw new FormatException();
                    result.Id = id;
                    break;
                case "mode":
                    if (value.GetString() is not ("mask" or "drop" or "hmac")) throw new FormatException();
                    result.Mode = value.GetString()!;
                    break;
                case "allowListOnly": result.AllowListOnly = value.GetBoolean(); break;
                case "patterns":
                    result.Detectors = new RedactionDetectors(value.EnumerateArray().Select(ReadText));
                    break;
                case "properties":
                    foreach (var item in value.EnumerateArray())
                        if (!result.Properties.Add(ReadText(item))) throw new FormatException();
                    break;
                default: throw new FormatException();
            }
        }
        return result;
    }

    private static string ReadText(JsonElement element)
    {
        var text = element.GetString();
        return !string.IsNullOrWhiteSpace(text) ? text : throw new FormatException();
    }
}
#pragma warning restore SUPEREXP001

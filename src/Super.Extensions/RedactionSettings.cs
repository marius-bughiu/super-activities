using System.Security.Cryptography;
using Super.Shared;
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
    internal HashSet<string> Properties { get; private init; } = new(StringComparer.Ordinal);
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
            // The operator's policy can replace hmac. A project without a valid key still withholds everything.
            bool replaced = (settings as RunConfiguration)?.WithoutPolicy(SuperExtensionsSettingKeys.RedactionPolicy) is { } own &&
                !string.IsNullOrWhiteSpace(own) && Parse(own).Mode == "hmac";
            if (policy.Mode == "hmac" || replaced)
            {
                var key = (settings as IConfigurationResolver)?.Resolve(SuperExtensionsSettingKeys.RedactionHmacKey, secret: true);
                if (key?.Source != ConfigurationSource.Asset) throw new FormatException();
                Span<byte> bytes = stackalloc byte[Pseudonym.KeySize];
                try
                {
                    if (!Pseudonym.TryReadKey(key.GetValue(), bytes)) throw new FormatException();
                }
                finally { CryptographicOperations.ZeroMemory(bytes); }
                if (policy.Mode == "hmac") policy.Credential = key;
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
        var document = RedactionDocument.Parse(json);
        var result = new RedactionSettings { Mode = document.Mode, AllowListOnly = document.AllowListOnly, Properties = document.Properties };
        if (document.Id != null) result.Id = document.Id;
        if (document.Patterns.Count > 0) result.Detectors = new RedactionDetectors(document.Patterns);
        return result;
    }
}
#pragma warning restore SUPEREXP001

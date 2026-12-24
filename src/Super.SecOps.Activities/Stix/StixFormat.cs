using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.SecOps.Activities;

/// <summary>Names and texts of the STIX 2.1 standard. https://docs.oasis-open.org/cti/stix/v2.1/os/stix-v2.1-os.html</summary>
internal static class StixFormat
{
    // Section 2.9 defines this namespace for observables.
    private static readonly byte[] ObservableNamespace = Convert.FromHexString("00abedb4aa42466c9c01fed23315a9b7");

    // https://github.com/oasis-open/cti-stix-common-objects/tree/main/extension-definition-specifications/tlp-2.0
    internal const string TlpExtension = "extension-definition--60a3c5c5-0d10-413e-aab3-9e08dde9e88d";
    internal const string TlpCreated = "2022-10-01T00:00:00.000Z";

    internal static readonly (TlpLevel Level, string Label, string Id)[] Tlp =
    [
        (TlpLevel.Clear, "clear", "marking-definition--94868c89-83c2-464b-929b-a1a8aa3c8487"),
        (TlpLevel.Green, "green", "marking-definition--bab4a63c-aed9-4cf5-a766-dfca5abac2bb"),
        (TlpLevel.Amber, "amber", "marking-definition--55d920b0-5e8b-4f79-9ee9-91f868d9b421"),
        (TlpLevel.AmberStrict, "amber+strict", "marking-definition--939a9414-2ddd-4d32-a0cd-375ea402b003"),
        (TlpLevel.Red, "red", "marking-definition--e828b379-4e03-4974-9ac4-e53a884c97c1")
    ];

    // Markings of TLP 1.0 from section 7.2.1.4, which older bundles still use.
    internal static readonly (TlpLevel Level, string Id)[] OldTlp =
    [
        (TlpLevel.Clear, "marking-definition--613f2e26-407d-48c7-9eca-b8e91df99dc9"),
        (TlpLevel.Green, "marking-definition--34098fce-860f-48ae-8e50-ebd3cc5e41da"),
        (TlpLevel.Amber, "marking-definition--f88d31f6-486f-44da-b317-01333bde0b82"),
        (TlpLevel.Red, "marking-definition--5e57c739-391a-4eb3-b6be-7d15ca92d5ed")
    ];

    /// <summary>The OASIS schemas check the version and variant of the UUID, so not every GUID fits.</summary>
    internal static bool IsIdentity(string id) => Regex.IsMatch(id,
        @"\Aidentity--[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[1-5][0-9a-fA-F]{3}-[89abAB][0-9a-fA-F]{3}-[0-9a-fA-F]{12}\z", RegexOptions.CultureInvariant);

    /// <summary>Object type, property path in a pattern and hash name of the kinds that are observables.</summary>
    internal static (string Type, string Path, string? Hash)? Observable(IndicatorType type) => type switch
    {
        IndicatorType.IPv4 => ("ipv4-addr", "ipv4-addr:value", null),
        IndicatorType.IPv6 => ("ipv6-addr", "ipv6-addr:value", null),
        IndicatorType.Domain => ("domain-name", "domain-name:value", null),
        IndicatorType.Url => ("url", "url:value", null),
        IndicatorType.Email => ("email-addr", "email-addr:value", null),
        IndicatorType.Md5 => ("file", "file:hashes.MD5", "MD5"),
        IndicatorType.Sha1 => ("file", "file:hashes.'SHA-1'", "SHA-1"),
        IndicatorType.Sha256 => ("file", "file:hashes.'SHA-256'", "SHA-256"),
        _ => null
    };

    /// <summary>
    /// Whether the standard allows a value in an observable. A name that breaks RFC 5890 and an email address with
    /// a letter outside ASCII are real, but a strict platform would refuse the whole bundle. A pattern can have any text.
    /// </summary>
    internal static bool CanBeObservable(IndicatorType type, string value) => type switch
    {
        IndicatorType.Domain => HostName.FollowsRfc5890(value),
        IndicatorType.Email => value.All(static c => c < 128) && HostName.FollowsRfc5890(value[(value.LastIndexOf('@') + 1)..]),
        _ => true
    };

    /// <summary>
    /// The value to write. ::ffff:203.0.113.5 becomes ::ffff:cb00:7105, because the OASIS schemas reject the
    /// first form of the same address.
    /// </summary>
    internal static string Value(Indicator indicator)
    {
        string value = indicator.Normalized;
        if (indicator.Type != IndicatorType.IPv6 || !value.Contains('.'))
            return value;
        int start = value.LastIndexOf(':') + 1;
        int end = value.IndexOf('/') is var slash and >= 0 ? slash : value.Length;
        IpNetwork.TryParseIPv4(value.AsSpan(start, end - start), fourParts: true, out uint address, out _);
        return string.Create(CultureInfo.InvariantCulture, $"{value[..start]}{address >> 16:x}:{address & 0xFFFF:x}{value[end..]}");
    }

    internal static string Pattern(IndicatorType type, string value)
    {
        string path = Observable(type)!.Value.Path;
        bool range = type is IndicatorType.IPv4 or IndicatorType.IPv6 && value.Contains('/');
        return $"[{path} {(range ? "ISSUBSET" : "=")} '{Escape(value)}']";
    }

    // Section 9.2 lets a backslash precede only a backslash or an apostrophe.
    private static string Escape(string value) => value.Replace(@"\", @"\\").Replace("'", @"\'");

    /// <summary>
    /// Returns the kind of a property such as url:value or file:hashes.'SHA-256', or null. Some producers write SHA256.
    /// </summary>
    internal static IndicatorType? TypeOf(string path) => Properties.TryGetValue(Plain(path), out var type) ? type : null;

    private static string Plain(string path) => path.Replace("'", "").Replace("\"", "").Replace("-", "");

    private static readonly Dictionary<string, IndicatorType> Properties = Enum.GetValues<IndicatorType>()
        .Where(static type => Observable(type) is not null).ToDictionary(static type => Plain(Observable(type)!.Value.Path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the value of a pattern with one comparison of a known property, which is what <see cref="Pattern"/> writes.
    /// Others return null. Evaluating patterns is out of scope.
    /// </summary>
    internal static (IndicatorType Type, string Value)? SingleValue(string pattern)
    {
        string body = pattern.Trim();
        if (body.Length < 2 || body[0] != '[' || body[^1] != ']')
            return null;
        body = body[1..^1].TrimStart();
        int end = body.IndexOfAny([' ', '\t', '\r', '\n', '=']);
        if (end < 0 || TypeOf(body[..end]) is not { } type)
            return null;
        var rest = body.AsSpan(end).Trim();
        if (rest.Length > 0 && rest[0] == '=')
            rest = rest[(rest.Length > 1 && rest[1] == '=' ? 2 : 1)..].TrimStart();
        else if (rest.StartsWith("ISSUBSET", StringComparison.Ordinal))
            rest = rest[8..].TrimStart();
        else
            return null;
        if (rest.Length < 2 || rest[0] != '\'')
            return null;
        var value = new StringBuilder();
        for (int i = 1; i < rest.Length; i++)
        {
            if (rest[i] == '\\' && i + 1 < rest.Length)
                value.Append(rest[++i]);
            else if (rest[i] == '\'')
                return i == rest.Length - 1 ? (type, value.ToString()) : null;
            else
                value.Append(rest[i]);
        }
        return null;
    }

    /// <summary>
    /// Identifier of an observable. Equal observables get equal identifiers in every tool that follows section 2.9.
    /// </summary>
    internal static string ObservableId(IndicatorType type, string value)
    {
        var (name, _, hash) = Observable(type)!.Value;
        string json = hash is null ? "{\"value\":" + Canonical(value) + "}" : "{\"hashes\":{" + Canonical(hash) + ":" + Canonical(value) + "}}";
        byte[] text = Encoding.UTF8.GetBytes(json);
        byte[] input = new byte[16 + text.Length];
        ObservableNamespace.CopyTo(input, 0);
        text.CopyTo(input, 16);
        byte[] id = StixSha1.Hash(input);
        id[6] = (byte)(id[6] & 0x0F | 0x50); // Version 5.
        id[8] = (byte)(id[8] & 0x3F | 0x80); // Variant of RFC 9562.
        string hex = Convert.ToHexString(id, 0, 16).ToLowerInvariant();
        return $"{name}--{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    /// <summary>Writes a JSON string as RFC 8785 requires, which differs from what System.Text.Json writes.</summary>
    internal static string Canonical(string value)
    {
        var json = new StringBuilder("\"", value.Length + 2);
        foreach (char c in value)
            _ = c switch
            {
                '"' or '\\' => json.Append('\\').Append(c),
                '\b' => json.Append(@"\b"),
                '\t' => json.Append(@"\t"),
                '\n' => json.Append(@"\n"),
                '\f' => json.Append(@"\f"),
                '\r' => json.Append(@"\r"),
                < ' ' => json.Append(@"\u00").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture)),
                _ => json.Append(c)
            };
        return json.Append('"').ToString();
    }

    /// <summary>Cuts a time to milliseconds, as <see cref="Time"/> writes it. Many tools cannot read more digits.</summary>
    internal static DateTime Round(DateTime time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMillisecond));

    internal static string Time(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

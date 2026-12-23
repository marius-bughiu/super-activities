using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Extensions;

/// <summary>One binding's outgoing HTTP settings. Only an authenticated proxy needs a credential lookup.</summary>
internal sealed class HttpProfileSettings
{
    private HttpProfileSettings() { }

    internal string ProxyMode { get; private set; } = "system";
    internal Uri? ProxyUrl { get; private set; }
    internal string[] Bypass { get; private set; } = [];
    internal string? ProxyUsername { get; private set; }
    internal string? ProxyPassword { get; private set; }
    internal string? CaBundle { get; private set; }
    internal string? ClientCertificate { get; private set; }
    internal StoreLocation StoreLocation { get; private set; } = StoreLocation.CurrentUser;
    internal SslProtocols Protocols { get; private set; } = SslProtocols.None;
    internal TimeSpan ConnectTimeout { get; private set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan RequestTimeout { get; private set; } = TimeSpan.FromSeconds(100);

    /// <summary>The same trust, identity and timeouts for a destination that needs no proxy.</summary>
    internal HttpProfileSettings WithoutProxy()
    {
        var direct = (HttpProfileSettings)MemberwiseClone();
        (direct.ProxyMode, direct.ProxyUrl, direct.Bypass) = ("none", null, []);
        (direct.ProxyUsername, direct.ProxyPassword) = (null, null);
        return direct;
    }

    internal static ArgumentException Invalid() =>
        new("Check the Super outbound HTTP settings and the proxy credential binding.");

#pragma warning disable SUPEREXP001
    internal static HttpProfileSettings Read(IConfigurationResolver settings, bool environmentPassword)
    {
        try
        {
            var result = Parse(settings.Resolve(HttpProfile.SettingsKey)?.GetValue());
            if (result.ProxyUsername == null) return result;
            var password = settings.Resolve(HttpProfile.ProxyPasswordKey, secret: true);
            if (password == null || (environmentPassword
                ? password.Source != ConfigurationSource.Environment
                : password.Source is not (ConfigurationSource.Asset or ConfigurationSource.Workflow)))
                throw new FormatException();
            var value = password.GetValue();
            if (string.IsNullOrWhiteSpace(value) ||
                environmentPassword && value.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase))
                throw new FormatException();
            result.ProxyPassword = value;
            return result;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // JSON, file path, URI and provider errors can all echo input.
            throw Invalid();
        }
    }
#pragma warning restore SUPEREXP001

    // Studio can check syntax without resolving credentials or opening certificates.
    // Only Read returns settings that can be used to construct a transport.
    internal static bool IsValid(string? json)
    {
        try { Parse(json); return true; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    private static HttpProfileSettings Parse(string? json)
    {
        var result = new HttpProfileSettings();
        if (json is { Length: > 16_384 }) throw new FormatException();
        if (string.IsNullOrWhiteSpace(json)) return result;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in document.RootElement.EnumerateObject())
        {
            if (!seen.Add(field.Name)) throw new FormatException();
            var value = field.Value;
            switch (field.Name)
            {
                case "proxyMode":
                    result.ProxyMode = Text(value);
                    if (result.ProxyMode is not ("system" or "explicit" or "none")) throw new FormatException();
                    break;
                case "proxyUrl": result.ProxyUrl = Proxy(Text(value)); break;
                case "bypass": result.Bypass = Hosts(value); break;
                case "proxyUsername":
                    result.ProxyUsername = Text(value);
                    if (result.ProxyUsername.Length > 256 || result.ProxyUsername.Contains(':')) throw new FormatException();
                    break;
                case "caBundle":
                    var path = Text(value);
                    if (path.Length > 4096 || !Path.IsPathFullyQualified(path) || Path.GetFileName(path) is "" or "." or "..")
                        throw new FormatException();
                    result.CaBundle = Path.GetFullPath(path);
                    break;
                case "clientCertificate":
                    var thumbprint = Text(value);
                    if (thumbprint.Length != 40 || !thumbprint.All(Uri.IsHexDigit)) throw new FormatException();
                    result.ClientCertificate = thumbprint.ToUpperInvariant();
                    break;
                case "storeLocation":
                    result.StoreLocation = Text(value) switch
                    {
                        "CurrentUser" => StoreLocation.CurrentUser,
                        "LocalMachine" => StoreLocation.LocalMachine,
                        _ => throw new FormatException()
                    };
                    break;
                case "minimumTls":
                    result.Protocols = Text(value) switch
                    {
                        "system" => SslProtocols.None,
                        "1.2" => SslProtocols.Tls12 | SslProtocols.Tls13,
                        "1.3" => SslProtocols.Tls13,
                        _ => throw new FormatException()
                    };
                    break;
                case "connectTimeoutMs": result.ConnectTimeout = Timeout(value); break;
                case "requestTimeoutMs": result.RequestTimeout = Timeout(value); break;
                default: throw new FormatException();
            }
        }
        if (result.ProxyMode == "explicit" && result.ProxyUrl == null ||
            result.ProxyMode != "explicit" && (result.ProxyUrl != null || result.ProxyUsername != null || seen.Contains("bypass")) ||
            result.ClientCertificate == null && seen.Contains("storeLocation"))
            throw new FormatException();
        return result;
    }

    private static string Text(JsonElement value)
    {
        var text = value.GetString();
        if (string.IsNullOrEmpty(text) || text.Trim() != text || text.Any(char.IsControl)) throw new FormatException();
        return text;
    }

    private static TimeSpan Timeout(JsonElement value) =>
        value.TryGetInt32(out int ms) && ms is >= 1 and <= 600_000 ? TimeSpan.FromMilliseconds(ms) : throw new FormatException();

    private static Uri Proxy(string text)
    {
        const string prefix = "http://";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Port == 0 ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            throw new FormatException();
        // Compare the original authority so URI normalization cannot hide user info,
        // a path such as /../, an empty query or an ambiguous numeric host.
        var authority = text[prefix.Length..];
        if (authority.EndsWith('/')) authority = authority[..^1];
        if (!authority.Equals(uri.Host, StringComparison.OrdinalIgnoreCase) &&
            !authority.Equals($"{uri.Host}:{uri.Port}", StringComparison.OrdinalIgnoreCase))
            throw new FormatException();
        Host(uri.DnsSafeHost);
        return uri;
    }

    private static string[] Hosts(JsonElement value)
    {
        if (value.GetArrayLength() > 64) throw new FormatException();
        var entries = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var item in value.EnumerateArray())
            if (!entries.Add(Host(Text(item)))) throw new FormatException();
        return entries.ToArray();
    }

    private static string Host(string text)
    {
        var wildcard = text.StartsWith("*.", StringComparison.Ordinal);
        var host = wildcard ? text[2..] : text;
        if (host.Length is 0 or > 253) throw new FormatException();
        if (IPAddress.TryParse(host, out var address))
        {
            if (wildcard || host.Contains('%') || host.StartsWith('[') ||
                address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != host)
                throw new FormatException();
            return address.ToString();
        }
        if (host.All(c => c is >= '0' and <= '9' or '.') ||
            host.Split('.').Any(label => !Regex.IsMatch(label, @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z")))
            throw new FormatException();
        return text.ToLowerInvariant();
    }
}

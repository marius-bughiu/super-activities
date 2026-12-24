using System.Globalization;
using System.Text;

namespace Super.SecOps.Activities;

/// <summary>Writes URLs so that equal addresses have equal text. Nothing is requested or resolved.</summary>
internal static class UrlForm
{
    private const string Hex = "0123456789ABCDEF";
    // Characters with a meaning that stay as they are. Browsers escape more of them in front of the at sign.
    private const string UserInfo = "!$&'()*+,";
    private const string Path = UserInfo + ";=:@/";

    // Schemes that point to a server. An empty path means / for those with a default path.
    private static readonly Dictionary<string, (string Port, bool HasPath)> Schemes = new(StringComparer.Ordinal)
    {
        ["http"] = ("80", true), ["https"] = ("443", true), ["ws"] = ("80", true), ["wss"] = ("443", true),
        ["ftp"] = ("21", true), ["ftps"] = ("990", true), ["sftp"] = ("22", true), ["ssh"] = ("22", false),
        ["telnet"] = ("23", false), ["smb"] = ("445", true), ["ldap"] = ("389", true), ["ldaps"] = ("636", true),
        ["rmi"] = ("1099", true), ["tcp"] = ("", false), ["udp"] = ("", false)
    };

    internal static bool IsScheme(string scheme) => Schemes.ContainsKey(scheme);

    /// <summary>Whether Refang can restore a scheme from hxxp. The case of hTtp would be lost.</summary>
    internal static bool IsPlainHttp(string written) => written is "http" or "https" or "HTTP" or "HTTPS";

    /// <summary>Returns the scheme behind hxxp, fxp or h**p, or null for other text.</summary>
    internal static string? Refang(string scheme)
    {
        static bool Hidden(char c) => c is 't' or 'x' or '*';
        if (scheme.Length is 4 or 5 && scheme[0] == 'h' && Hidden(scheme[1]) && Hidden(scheme[2]) && scheme[3] == 'p' && (scheme.Length == 4 || scheme[4] == 's'))
            return "http" + scheme[4..];
        if (scheme.Length is 3 or 4 && scheme[0] == 'f' && Hidden(scheme[1]) && scheme[2] == 'p' && (scheme.Length == 3 || scheme[3] == 's'))
            return "ftp" + scheme[3..];
        return null;
    }

    /// <summary>Joins the parts of a URL. The rest starts with its path, query or fragment and can be empty.</summary>
    internal static string Normalize(string scheme, string userInfo, string host, string port, string rest)
    {
        var url = new StringBuilder(scheme).Append("://");
        // As in browsers, the first colon starts the password, and only one at sign is left.
        int colon = userInfo.IndexOf(':');
        Encode(url, colon < 0 ? userInfo : userInfo[..colon], UserInfo);
        if (colon >= 0 && colon != userInfo.Length - 1)
            Encode(url.Append(':'), userInfo[(colon + 1)..], UserInfo);
        if (userInfo.Length != 0 && userInfo != ":")
            url.Append('@');
        url.Append(host);
        // Port 080 is port 80. Port 0 is not the default port, although no server listens there.
        if (port.Length != 0)
            port = port.TrimStart('0') is { Length: > 0 } digits ? digits : "0";
        if (port.Length != 0 && port != Schemes[scheme].Port)
            url.Append(':').Append(port);

        int pathEnd = rest.AsSpan().IndexOfAny('?', '#');
        string path = (pathEnd < 0 ? rest : rest[..pathEnd]).Replace('\\', '/');
        string tail = pathEnd < 0 ? "" : rest[pathEnd..];
        path = RemoveDotSegments(Encode(new StringBuilder(), path, Path).ToString());
        url.Append(path.Length == 0 && Schemes[scheme].HasPath ? "/" : path);
        int fragment = tail.IndexOf('#');
        Encode(url, fragment < 0 ? tail : tail[..fragment], Path + "?");
        if (fragment >= 0)
            Encode(url.Append('#'), tail[(fragment + 1)..], Path + "?");
        return url.ToString();
    }

    /// <summary>Host of a normalized URL.</summary>
    internal static string HostOf(string url)
    {
        int start = url.IndexOf("://", StringComparison.Ordinal) + 3;
        int end = url.IndexOfAny(['/', '?', '#'], start);
        string authority = end < 0 ? url[start..] : url[start..end];
        authority = authority[(authority.LastIndexOf('@') + 1)..];
        int port = authority.LastIndexOf(':');
        return port > authority.LastIndexOf(']') ? authority[..port] : authority;
    }

    internal static string WithoutFragment(string url) => url.IndexOf('#') is var at and >= 0 ? url[..at] : url;

    /// <summary>
    /// Decodes %65 in a host name, as browsers do. An encoded full-width letter or ideographic dot has the same meaning
    /// as a written one. Returns null for bytes that are not UTF-8.
    /// </summary>
    internal static string? DecodeHost(string host)
    {
        if (!host.Contains('%'))
            return host;
        var bytes = new List<byte>(host.Length);
        for (int i = 0; i < host.Length; i++)
            if (host[i] == '%' && i + 2 < host.Length && Ascii.IsHex(host[i + 1]) && Ascii.IsHex(host[i + 2]))
            {
                bytes.Add(byte.Parse(host.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                i += 2;
            }
            else
                bytes.AddRange(Encoding.UTF8.GetBytes(host[i].ToString()));
        try { return SourceText.Plain(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes.ToArray())); }
        catch (DecoderFallbackException) { return null; }
    }

    // Unreserved characters are written plainly, %2f becomes %2F and everything else that RFC 3986 does not
    // allow is percent-encoded.
    private static StringBuilder Encode(StringBuilder output, string text, string allowed)
    {
        Span<byte> bytes = stackalloc byte[4];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '%' && i + 2 < text.Length && Ascii.IsHex(text[i + 1]) && Ascii.IsHex(text[i + 2]))
            {
                byte value = byte.Parse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                if (IsUnreserved((char)value))
                    output.Append((char)value);
                else
                    output.Append('%').Append(Hex[value >> 4]).Append(Hex[value & 15]);
                i += 2;
            }
            else if (IsUnreserved(c) || allowed.Contains(c))
            {
                output.Append(c);
            }
            else
            {
                Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out int consumed);
                i += consumed - 1;
                foreach (byte value in bytes[..rune.EncodeToUtf8(bytes)])
                    output.Append('%').Append(Hex[value >> 4]).Append(Hex[value & 15]);
            }
        }
        return output;
    }

    private static bool IsUnreserved(char c) => Ascii.IsLetterOrDigit(c) || c is '-' or '.' or '_' or '~';

    private static string RemoveDotSegments(string path)
    {
        if (!path.Contains("/.", StringComparison.Ordinal))
            return path;
        var kept = new List<string>();
        string[] segments = path.Split('/');
        // The first segment is empty, because a path starts with a slash.
        for (int i = 1; i < segments.Length; i++)
        {
            bool last = i == segments.Length - 1;
            if (segments[i] == "..")
            {
                if (kept.Count != 0)
                    kept.RemoveAt(kept.Count - 1);
            }
            else if (segments[i] != ".")
            {
                kept.Add(segments[i]);
                continue;
            }
            if (last)
                kept.Add("");
        }
        return "/" + string.Join('/', kept);
    }
}

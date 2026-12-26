using System.Globalization;
using System.Text;

namespace Super.SecOps.Activities;

internal sealed partial class IndicatorScanner
{
    private const int MaxScheme = 10;
    private const int MaxAuthority = 300;

    private void ScanUrls()
    {
        for (int i = 1; i < _text.Length; i++)
            if (_text[i] == ':' && IsSlash(_text[i + 1]) && IsSlash(_text[i + 2]) && !_text.IsTaken(i) && TryUrl(i, out int end))
                i = end - 1;
    }

    private bool TryUrl(int colon, out int end)
    {
        end = colon;
        int start = colon;
        while (colon - start <= MaxScheme && (Ascii.IsLetterOrDigit(_text[start - 1]) || _text[start - 1] == '*') && !_text.IsTaken(start - 1))
            start--;
        if (start == colon || colon - start > MaxScheme)
            return false;
        string written = _text.Slice(start, colon);
        // Markdown can put asterisks in front of a link.
        string trimmed = written.TrimStart('*');
        (start, written) = (colon - trimmed.Length, trimmed);
        string scheme = written.ToLowerInvariant();
        string? refanged = UrlForm.Refang(scheme);
        if (refanged is null && !UrlForm.IsScheme(scheme))
            return false;

        int hostStart = colon + 3;
        while (hostStart < colon + 6 && IsSlash(_text[hostStart]))
            hostStart++;
        int userInfo = SkipUserInfo(start, hostStart);
        // In http://http://evil.example the second one is the address.
        if (!TryHost(userInfo, out int hostEnd, out string host, out var hints) || StartsUrl(userInfo))
            return false;
        string port = ReadPort(hostEnd, out int rest);
        end = IsRest(_text[rest]) ? ReadRest(start, rest) : rest;

        CorrectScheme(start, written, refanged);
        ReadInnerUrls(rest, end);
        // A scheme in bold or full-width letters opens nothing. The reader types the whole text in plain letters.
        bool typed = _text.Original(start, colon).Any(static c => c >= 128);
        string user = userInfo == hostStart ? "" : typed ? _text.Slice(hostStart, userInfo - 1) : _text.Written(hostStart, userInfo - 1);
        string normalized = UrlForm.Normalize(refanged ?? scheme, user, host, port, typed ? _text.Slice(rest, end) : Rest(rest, end));
        return Add(IndicatorType.Url, start, end, normalized, hints, colon, hostStart, hostEnd);
    }

    // The host ends at the first character, so a full-width slash there is read as a slash.
    private string Rest(int start, int end) => start == end ? "" : _text[start] + _text.Written(start + 1, end);

    /// <summary>Restores the letters of hxxp. The new letters follow the case of the last one.</summary>
    private void CorrectScheme(int start, string written, string? refanged)
    {
        if (refanged is null)
            return;
        for (int i = 0; i < written.Length; i++)
            if (refanged[i] != char.ToLowerInvariant(written[i]))
                _text.Correct(start + i, char.IsUpper(written[^1]) ? 'T' : 't');
    }

    /// <summary>
    /// Finds the start of the host behind user names such as paypal.com;login@. The last at sign in front of the
    /// path counts, as in browsers. The search ends at the first slash, so no character is read by two URLs.
    /// </summary>
    private int SkipUserInfo(int start, int hostStart)
    {
        var (userInfo, round, listed) = (hostStart, 0, false);
        for (int i = hostStart; IsUserInfo(_text[i]); i++)
        {
            char c = _text[i];
            // The bracket or quotation mark around the URL ends it.
            if (c == '(')
                round++;
            else if ((c == ')' && --round < 0 && _text[start - 1] == '(') || (c == '\'' && _text[start - 1] == '\''))
                break;
            listed |= c is '(' or ')' or ',' or ';' or '\'';
            if (c == '@')
                userInfo = i + 1;
        }
        // Prose also writes https://example.com(@user). A name without a dot is no reason to skip the first host.
        if (listed && userInfo != hostStart && !_whole && !(TryHost(userInfo, out _, out string host, out _) && (host.Contains('.') || host[0] == '[')))
            return hostStart;
        return userInfo;
    }

    /// <summary>
    /// Restores and marks the schemes and hosts of URLs inside a path or query, as in
    /// https://web.archive.org/web/2026/http://evil.example/. Without this they stay clickable after defanging.
    /// The host does not have to be valid, because a mail program can be less strict.
    /// </summary>
    private void ReadInnerUrls(int from, int end)
    {
        for (int colon = from; colon + 3 < end; colon++)
        {
            if (_text[colon] != ':' || !IsSlash(_text[colon + 1]) || !IsSlash(_text[colon + 2]))
                continue;
            int start = colon;
            while (start > from && colon - start < MaxScheme && (Ascii.IsLetterOrDigit(_text[start - 1]) || _text[start - 1] == '*'))
                start--;
            // In u%3Dhttp:// the scheme starts behind the D.
            string? refanged = null;
            while (start < colon && (refanged = UrlForm.Refang(_text.Slice(start, colon).ToLowerInvariant())) is null
                && !UrlForm.IsScheme(_text.Slice(start, colon).ToLowerInvariant()))
                start++;
            if (start == colon)
                continue;
            CorrectScheme(start, _text.Slice(start, colon), refanged);

            int first = colon + 3;
            while (first < end && IsSlash(_text[first]))
                first++;
            int last = first;
            while (last < end && !IsRest(_text[last]) && _text[last] != '&')
                last++;
            bool plain = UrlForm.IsPlainHttp(_text.Original(start, colon));
            for (int i = start; i < colon; i++)
                if (plain && _text[i] is 't' or 'T')
                    _text.MarkInner(i);
            if (!plain && !_text.Defanged(start, colon).Any)
                _text.MarkInner(colon);
            bool brackets = false;
            for (int i = first; i < last; i++)
            {
                brackets = _text[i] == '[' || (brackets && _text[i] != ']');
                // Refang reads [.] only between other characters.
                if ((_text[i] is '.' or '@' || (brackets && _text[i] == ':')) && !IsBlank(_text[i - 1]) && !IsBlank(_text[i + 1]))
                    _text.MarkInner(i);
            }
            colon = last - 2; // In http://http:// the second colon is the last character of the first host.
        }
    }

    /// <summary>
    /// Reports evil.example/path, which has no scheme, as a URL. Returns false when no path follows. A text of its
    /// own can also have a port, a query or a single slash.
    /// </summary>
    private bool TryPath(int start, int hostEnd, string host, IndicatorHints hints)
    {
        string port = ReadPort(hostEnd, out int at);
        bool only = _whole && (_text[at] is '/' or '?' or '#' || (at == _text.Length && port.Length != 0));
        if (!only && _text[at] != '/')
            return false;
        int end = ReadRest(start, at);
        // Port lists write 203.0.113.5:443/tcp.
        if ((end <= at + 1 && !only) || (end > at && _text.Slice(at + 1, end).ToLowerInvariant() is "tcp" or "udp"))
            return false;
        ReadInnerUrls(at, end);
        string normalized = UrlForm.Normalize("http", "", host, port, Rest(at, end));
        return Add(IndicatorType.Url, start, end, normalized, hints | IndicatorHints.AssumedScheme, 0, start, hostEnd);
    }

    /// <summary>Reads an address or a name in front of a port or path.</summary>
    private bool TryHost(int start, out int end, out string host, out IndicatorHints hints)
    {
        (end, host, hints) = (start, "", 0);
        if (_text[start] == '[')
        {
            while (end - start < 80 && _text[end] is not (']' or '\0'))
                end++;
            int zone = start + 1;
            while (zone < end && _text[zone] != '%')
                zone++;
            if (_text[end] != ']' || !IpNetwork.TryParseIPv6(_text.Slice(start + 1, zone), 128, out var v6))
                return false;
            end++;
            host = $"[{v6.ToString(IndicatorType.IPv6)}]";
            hints = v6.IsNonPublic ? IndicatorHints.NonPublicHost : 0;
            return true;
        }

        while (end - start < MaxAuthority && (SourceText.IsNameCharacter(_text[end]) || (_text[end] == '%' && Ascii.IsHex(_text[end + 1]) && Ascii.IsHex(_text[end + 2]))))
            end++;
        end = CutUnspacedText(start, end);
        int stop = end;
        if (!IsRest(_text[end]) && _text[end] != ':')
            while (end > start && _text[end - 1] is '.' or '-' or '_')
                end--;
        // The rest of the name is not readable, so the part in front is another name.
        if (end == start || _text.IsLetterPair(stop) || UrlForm.DecodeHost(_text.Slice(start, end)) is not { } name)
            return false;
        if (EndsInNumber(name))
        {
            // A circled digit behind the last dot can be a footnote or the last part of the address.
            if (_text[stop - 1] == '.' && SourceText.StyledDigit(_text[stop]) != '\0')
                return false;
            if (!IpNetwork.TryParseIPv4(name.TrimEnd('.'), fourParts: false, out uint address, out bool unusual))
                return false;
            var network = IpNetwork.FromIPv4(address);
            host = network.ToString(IndicatorType.IPv4);
            hints = (network.IsNonPublic ? IndicatorHints.NonPublicHost : 0) | (unusual ? IndicatorHints.UnusualAddressForm : 0);
            return true;
        }
        if (HostName.Normalize(name, out hints) is not { } ascii)
            return false;
        host = ascii;
        if ((hints & IndicatorHints.NonPublicHost) == 0 && !_suffixes.IsListed(host))
            hints |= IndicatorHints.UnlistedSuffix;
        return true;
    }

    /// <summary>Whether browsers read a host as an IPv4 address. See https://url.spec.whatwg.org/#ends-in-a-number-checker.</summary>
    internal static bool EndsInNumber(string name)
    {
        name = name.TrimEnd('.');
        var last = name.AsSpan(name.LastIndexOf('.') + 1);
        if (last.Length > 1 && last[0] == '0' && last[1] is 'x' or 'X')
            last = last[2..];
        else if (last.Length == 0)
            return false;
        else
            foreach (char c in last)
                if (!Ascii.IsDigit(c))
                    return false;
        foreach (char c in last)
            if (!Ascii.IsHex(c))
                return false;
        return true;
    }

    /// <summary>Returns the digits of a port, or an empty text without a valid one.</summary>
    private string ReadPort(int hostEnd, out int end)
    {
        end = hostEnd;
        if (_text[hostEnd] != ':')
            return "";
        if (IsRest(_text[hostEnd + 1]))
            end++; // http://example.com:/ has an empty port.
        int last = hostEnd + 1;
        while (last - hostEnd <= 6 && Ascii.IsDigit(_text[last]))
            last++;
        string port = _text.Slice(hostEnd + 1, last);
        if (port.Length is 0 or > 5 || int.Parse(port, CultureInfo.InvariantCulture) > 65535)
            return "";
        end = last;
        return port;
    }

    /// <summary>Finds the end of a path, query and fragment in running text.</summary>
    private int ReadRest(int start, int from)
    {
        if (_whole)
            return _text.Length;
        var (round, square, curly, end) = (0, 0, 0, from);
        for (; end < _text.Length; end++)
        {
            char c = _text[end];
            if (c <= ' ' || c is '"' or '<' or '>' or '|' or '^' or '`' or '\u007F')
                break;
            if (c == '(') round++;
            else if (c == '[') square++;
            else if (c == '{') curly++;
            // A bracket that was opened before the URL ends it, as in Markdown.
            else if ((c == ')' && --round < 0) || (c == ']' && --square < 0) || (c == '}' && --curly < 0)) break;
            else if (c is ',' or ';' && StartsUrl(end + 1)) break;
            else if (c == '\'' && start > 0 && _text[start - 1] == '\'') break;
            // Logs and JSON write a line break as \n.
            else if (c == '\\' && _text[end + 1] is 'n' or 'r' or 't' or '"' or 'u') break;
            else if (c == '.' && _text.Raw(end)[0] == '\u3002') break;
            else if (c >= 128)
            {
                int size = ForeignSize(end);
                if (size == 0)
                    break;
                end += size - 1;
            }
        }
        while (end > from)
        {
            int size = _text[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '*' or '\\' or '(' or '[' or '{' ? 1 : TrailingSign(from, end);
            if (size == 0)
                break;
            end -= size;
        }
        return end;
    }

    /// <summary>
    /// Returns the length of a letter or sign outside ASCII that belongs to a path, or 0. Browsers accept every
    /// character there. In running text, quotation marks, brackets and dashes of all scripts end the URL.
    /// </summary>
    private int ForeignSize(int index)
    {
        char c = _text[index];
        bool pair = char.IsSurrogatePair(c, _text[index + 1]);
        if (!pair && char.IsSurrogate(c))
            return 0;
        int code = pair ? char.ConvertToUtf32(c, _text[index + 1]) : c, size = pair ? 2 : 1;
        if (IsSign(code))
            return StartsUrl(index + size) ? 0 : size;
        bool unspaced = pair ? code >= 0x20000 : IsUnspaced(c);
        return (pair ? Rune.IsLetterOrDigit(new Rune(code)) : SourceText.IsNameCharacter(c)) && !(unspaced && Ascii.IsLetterOrDigit(_text[index - 1])) ? size : 0;
    }

    /// <summary>Returns the length of an emoji or another sign at the end, or 0. Posts write it behind a URL without a space.</summary>
    private int TrailingSign(int from, int end)
    {
        char c = _text[end - 1];
        if (c is '\uFE0E' or '\uFE0F') // They choose between an emoji and its plain form.
            return 1;
        if (char.IsSurrogate(c))
            return end - 2 >= from && char.IsSurrogatePair(_text[end - 2], c) && IsSign(char.ConvertToUtf32(_text[end - 2], c)) ? 2 : 0;
        return IsSign(c) ? 1 : 0;
    }

    /// <summary>Emoji, currencies and other signs. An arrow stands between two URLs, and the lines of a table around one.</summary>
    private static bool IsSign(int code) => code >= 128
        && Rune.GetUnicodeCategory(new Rune(code)) is UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
            or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol or UnicodeCategory.EnclosingMark
        && code is not ((>= 0x2190 and <= 0x21FF) or (>= 0x2500 and <= 0x259F) or (>= 0x2794 and <= 0x27BE) or (>= 0x27F0 and <= 0x27FF)
            or (>= 0x2900 and <= 0x297F) or (>= 0x2B00 and <= 0x2B4F) or (>= 0x1F800 and <= 0x1F8FF));

    private bool StartsUrl(int start)
    {
        int end = start;
        while (end - start <= MaxScheme && (Ascii.IsLetter(_text[end]) || _text[end] == '*'))
            end++;
        return end > start && _text[end] == ':' && IsSlash(_text[end + 1]) && IsSlash(_text[end + 2]);
    }

    /// <summary>
    /// Chinese, Japanese, Korean and Thai text has no spaces around a name. Ends a name where such text follows
    /// an ASCII letter in the same label.
    /// </summary>
    private int CutUnspacedText(int start, int end)
    {
        for (int i = start + 1; i < end; i++)
            if (IsUnspaced(_text[i]) && Ascii.IsLetterOrDigit(_text[i - 1]))
                return i;
        return end;
    }

    private static bool IsUnspaced(char c) => c is (>= '\u0E00' and <= '\u0E7F') or (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u9FFF') or (>= '\uAC00' and <= '\uD7AF');
    private static bool IsBlank(char c) => c == '\0' || char.IsWhiteSpace(c);
    private static bool IsSlash(char c) => c is '/' or '\\';
    private static bool IsRest(char c) => c is '/' or '\\' or '?' or '#';
    private static bool IsUserInfo(char c) => SourceText.IsNameCharacter(c) || c is '~' or '%' or '!' or '$' or '&' or '\'' or '(' or ')' or '*' or '+' or ',' or ';' or '=' or ':' or '@';
}

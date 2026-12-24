using System.Globalization;

namespace Super.SecOps.Activities;

internal sealed partial class IndicatorScanner
{
    private const int MaxLocalPart = 64;

    // Files that reports mention often. Those that are also top-level domains need brackets, a path or a third
    // label to count as a domain.
    private static readonly HashSet<string> FileExtensions = new(StringComparer.Ordinal)
    {
        "7z", "apk", "asp", "aspx", "bak", "bat", "bin", "bmp", "bz2", "c", "cab", "cer", "cfg", "class", "cmd", "conf", "config", "cpp",
        "crt", "cs", "css", "csv", "dat", "db", "deb", "dll", "dmg", "doc", "docm", "docx", "drv", "elf", "eml", "exe", "gif", "gz", "h",
        "hta", "htm", "html", "ico", "img", "inf", "ini", "iso", "jar", "java", "jpeg", "jpg", "js", "jse", "json", "jsp", "key", "lnk",
        "log", "md", "mov", "mp3", "mp4", "msg", "msi", "msix", "ocx", "pcap", "pdb", "pdf", "pem", "pfx", "php", "png", "ppt", "pptx",
        "ps", "ps1", "psd1", "psm1", "pub", "py", "pyc", "rar", "reg", "rpm", "rtf", "scr", "sh", "so", "sql", "svg", "swf", "sys", "tar",
        "tgz", "tmp", "ts", "txt", "url", "vb", "vbe", "vbs", "war", "wsf", "xaml", "xls", "xlsb", "xlsm", "xlsx", "xml", "yaml", "yar",
        "yara", "yml", "zip"
    };

    private static readonly HashSet<string> Products = new(StringComparer.Ordinal) { "ado.net", "asp.net", "ml.net", "vb.net" };

    private static readonly HashSet<string> VersionWords = new(StringComparer.Ordinal)
        { "v", "ver", "version", "versions", "build", "release", "firmware", "fileversion", "productversion", "section", "chapter" };

    private static readonly string[] VersionRanges = ["earlier", "later", "older", "newer", "below", "above"];

    private void ScanEmails()
    {
        for (int at = 1; at < _text.Length; at++)
        {
            if (_text[at] != '@' || _text.IsTaken(at))
                continue;
            int start = at;
            while (at - start < MaxLocalPart && start > 0 && IsLocalPart(_text[start - 1]) && !_text.IsTaken(start - 1))
                start--;
            bool cut = IsLocalPart(_text[start - 1]);
            if (_text[start - 1] == '=')
            {
                start = SkipEquals(start, at);
                cut = at - start > MaxLocalPart;
            }
            bool half = _text.IsLetterPair(start - 2);
            // The dots in "it said...ana@example.com" belong to the text in front.
            int prose = _text.Slice(start, at).LastIndexOf("...", StringComparison.Ordinal);
            if (prose >= 0)
                (start, cut, half) = (start + prose + 3, false, false);
            // The quotation mark in 'user@example.com' does not belong to the name.
            while (start < at && _text[start] is '.' or '-' or '\'')
                start++;
            int end = at + 1;
            while (end - at < MaxAuthority && SourceText.IsNameCharacter(_text[end]) && !_text.IsTaken(end))
                end++;
            end = TrimEnd(at + 1, CutUnspacedText(at + 1, end));
            if (half)
                _text.Take(start, end);
            if (cut || half || !IsMailbox(_text.Slice(start, at)) || !TryDomain(at + 1, end, email: true, out string domain, out var hints))
                continue;
            // git@host.example:team/project is the address of a repository.
            if (_text[end] == ':' && _text.Slice(start, at) == "git")
                hints |= IndicatorHints.LikelyCodeOrProse;
            Add(IndicatorType.Email, start, end, _text.Slice(start, at).ToLowerInvariant() + "@" + domain, hints, 0, at, end);
            at = end;
        }
    }

    // RFC 5322 also allows $ * / = ? ^ ` { | and }. In running text they are more often between two values.
    private static bool IsLocalPart(char c) => SourceText.IsNameCharacter(c) || c is '+' or '%' or '\'' or '&' or '#' or '!' or '~';

    // Tags of the Sender Rewriting Scheme and of Bounce Address Tag Validation.
    private static readonly string[] SenderTags = ["srs0", "srs1", "prvs", "msprvs1", "btv1"];

    /// <summary>
    /// Mail servers put the address of a reader into the one that receives errors, as in bounce+ana=example.com@list.example
    /// and SRS0=x1=CD=example.com=ana@relay.example. The text behind the last equals sign alone would be an address
    /// that does not exist. In user=ana@example.com it is the address.
    /// </summary>
    private int SkipEquals(int last, int at)
    {
        int start = last;
        while (at - start < 2 * MaxLocalPart && start > 0 && (IsLocalPart(_text[start - 1]) || _text[start - 1] is '=' or '/') && !_text.IsTaken(start - 1))
            start--;
        for (int i = start; i < last; i++)
            if (!SourceText.IsNameCharacter(_text[i - 1])
                && Array.Exists(SenderTags, tag => Follows(i, tag) && _text[i + tag.Length] is '=' or '+' or '-'))
                return i;

        int first = last - 1;
        while (first > start && (SourceText.IsNameCharacter(_text[first - 1]) || _text[first - 1] == '+'))
            first--;
        string front = _text.Slice(first, last - 1);
        // The name in user=jin.kim@example.com also looks like a domain. The word in front makes the difference.
        bool sender = front.Contains('+') || front.Contains("bounce", StringComparison.OrdinalIgnoreCase)
            || (front.Contains('-') && front.Any(Ascii.IsDigit));
        return sender && TryDomain(last, at, email: false, out _, out _) ? first : last;
    }

    /// <summary>
    /// Reads a text of its own as an address with every character that RFC 5322 allows. Lists write *@example.com for
    /// all users, and a question mark starts a query. A quotation mark or a hyphen in front does not belong to the
    /// name, and two slashes start a host.
    /// </summary>
    private bool TryMailbox()
    {
        int at = _text.Length - 1;
        while (at > 0 && _text[at] != '@')
            at--;
        char first = _text[0];
        if (at is < 1 or > MaxLocalPart || first is '-' or '\'' or '`' || (first == '/' && _text[1] == '/')
            || (first >= 128 && !SourceText.IsNameCharacter(first)))
            return false;
        string user = _text.Slice(0, at);
        if (user.Contains('*') || user.Contains('?') || !IsMailbox(user) || TrimEnd(at + 1, CutUnspacedText(at + 1, _text.Length)) != _text.Length
            || !TryDomain(at + 1, _text.Length, email: true, out string domain, out var hints))
            return false;
        _found.Clear();
        return Add(IndicatorType.Email, 0, _text.Length, user.ToLowerInvariant() + "@" + domain, hints, 0, at, _text.Length);
    }

    /// <summary>Checks a name with at least two labels. An unknown suffix needs brackets, an email address or a text of its own.</summary>
    private bool TryDomain(int start, int end, bool email, out string ascii, out IndicatorHints hints)
    {
        (ascii, hints) = ("", 0);
        if (end - start < 3 || HostName.Normalize(_text.Slice(start, end), out hints) is not { } name)
            return false;
        int dot = name.LastIndexOf('.');
        string suffix = name[(dot + 1)..];
        ascii = name;
        if (dot < 0 || EndsInNumber(name))
            return _whole && !email && name == "localhost";
        if (HostName.IsReserved(name))
            return true;
        if (_suffixes.IsListed(name))
            return _suffixes.RegistrableDomain(name, includePrivate: false) is not null;
        hints |= IndicatorHints.UnlistedSuffix;
        return !FileExtensions.Contains(suffix) && (_whole || _text.Defanged(start, end).Strong || email);
    }

    /// <summary>Colons and hexadecimal digits, with an optional zone such as %eth0 and an optional prefix length.</summary>
    private void ScanIPv6()
    {
        for (int start = 0; start < _text.Length; start++)
        {
            if (!IsIPv6(_text[start]) || _text.IsTaken(start))
                continue;
            int end = start + 1;
            int colons = _text[start] == ':' ? 1 : 0;
            for (; IsIPv6(_text[end]) && !_text.IsTaken(end); end++)
                colons += _text[end] == ':' ? 1 : 0;
            if (colons >= 2)
                ReadIPv6(start, end);
            start = end;
        }
    }

    private static bool IsIPv6(char c) => Ascii.IsHex(c) || c is ':' or '.';

    private void ReadIPv6(int start, int end)
    {
        int label = start;
        while (label < end && _text[label] != ':')
            label++;
        // The last letters of a label such as src: or [IPv6: look like the first group. Behind x2001: nothing is certain.
        if (Ascii.IsLetterOrDigit(_text[start - 1]) || label - start > 4)
        {
            if (label - start == 4 && _text.Slice(start, label).Any(Ascii.IsDigit))
                return;
            start = label;
            // C++ names have two colons, an address such as ::1 behind a label has three.
            if (_text[++start] == ':' && _text[start + 1] != ':')
                return;
        }
        else if (_text[start] == ':' && _text[start + 1] != ':')
            start++;
        while (end > start && (_text[end - 1] == '.' || (_text[end - 1] == ':' && _text[end - 2] != ':')))
            end--;
        string text = _text.Slice(start, Math.Min(end, start + 50));
        bool goesOn = SourceText.IsNameCharacter(_text[end]) && !(_text[end] == '.' && !Ascii.IsLetterOrDigit(_text[end + 1]));
        if (SourceText.IsNameCharacter(_text[start - 1]) || goesOn || !(_whole || LooksLikeIPv6(text))
            || !IpNetwork.TryParseIPv6(text, 128, out var network))
            return;
        if (_text[end] == '%' && Ascii.IsLetterOrDigit(_text[end + 1]))
            for (end++; end - start < 80 && SourceText.IsNameCharacter(_text[end]) && _text[end] != '.';)
                end++;
        int prefix = ReadPrefix(end, 128, out int last);
        if (prefix >= 0)
            (network, end) = (network.Truncate(prefix), last);
        Add(IndicatorType.IPv6, start, end, network.ToString(IndicatorType.IPv6), network.IsNonPublic ? IndicatorHints.NonPublicHost : 0);
    }

    /// <summary>C++ names such as ab::cd, slices such as [::2] and eight pairs of a hardware address also parse as IPv6.</summary>
    private static bool LooksLikeIPv6(string text)
    {
        string[] groups = text.Split(':', StringSplitOptions.RemoveEmptyEntries);
        return text.Any(Ascii.IsDigit) && !(groups.Length == 8 && groups.All(static group => group.Length == 2))
            && (groups.Length > 1 || !text.StartsWith("::", StringComparison.Ordinal) || text == "::1" || text.Contains('.'));
    }

    /// <summary>Returns the prefix length behind an address, or -1.</summary>
    private int ReadPrefix(int end, int max, out int last)
    {
        last = end;
        if (_text[end] != '/')
            return -1;
        last = Digits(end + 1);
        if (last - end is 1 or > 4 || SourceText.IsNameCharacter(_text[last]) && _text[last] != '.' || _text[last] == '/'
            || (_text[last] == '.' && Ascii.IsLetterOrDigit(_text[last + 1])))
            return -1;
        int prefix = int.Parse(_text.Slice(end + 1, last), CultureInfo.InvariantCulture);
        return prefix <= max ? prefix : -1;
    }

    /// <summary>IPv4 addresses, domains and URLs without a scheme are runs of letters, digits, dots and hyphens.</summary>
    private void ScanNames()
    {
        for (int start = 0; start < _text.Length; start++)
        {
            if (!SourceText.IsNameCharacter(_text[start]) || _text.IsTaken(start))
                continue;
            var (end, dots, ascii, unspaced) = (start, false, true, false);
            for (; SourceText.IsNameCharacter(_text[end]) && !_text.IsTaken(end); end++)
            {
                dots |= _text[end] == '.';
                ascii &= _text[end] < 128;
                unspaced |= IsUnspaced(_text[end]);
            }
            // Behind a letter that is not readable the run is only the end of a name.
            if ((dots || _whole) && !_text.IsLetterPair(start - 2) && !(ReadName(start, end, unspaced)) && !ascii)
                ReadAsciiNames(start, end);
            start = end;
        }
    }

    private void ReadAsciiNames(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            int first = i;
            while (i < end && _text[i] < 128)
                i++;
            if (i > first)
                ReadName(first, i, unspaced: false);
        }
    }

    private bool ReadName(int start, int end, bool unspaced)
    {
        while (start < end && _text[start] is '.' or '-')
            start++;
        end = TrimEnd(start, end);
        // Text without spaces around a name is read again without its letters.
        if (unspaced && Mixed(start, end))
            return false;
        return end - start <= MaxAuthority && (Ascii.IsDigit(_text[start]) && (TryIPv4(start, end) || TryIPv4Range(start, end)) || TryName(start, end));
    }

    private bool Mixed(int start, int end)
    {
        for (int i = start + 1; i < end; i++)
            if (_text[i - 1] != '.' && _text[i] != '.' && IsUnspaced(_text[i]) != IsUnspaced(_text[i - 1]))
                return true;
        return false;
    }

    private int TrimEnd(int start, int end)
    {
        while (end > start && _text[end - 1] is '.' or '-' or '_')
            end--;
        return end;
    }

    private bool TryIPv4(int start, int end)
    {
        if (!IpNetwork.TryParseIPv4(_text.Slice(start, end), fourParts: true, out uint address, out bool unusual))
            return false;
        var network = IpNetwork.FromIPv4(address);
        var hints = unusual ? IndicatorHints.UnusualAddressForm : 0;
        if (IsVersion(start, end))
            hints |= IndicatorHints.LikelyVersion;
        int prefix = ReadPrefix(end, 32, out int last);
        if (prefix >= 0)
            (network, end) = (IpNetwork.FromIPv4(address, prefix), last);
        if (network.IsNonPublic)
            hints |= IndicatorHints.NonPublicHost;
        // In 203.0.113.5/203.0.113.9 and in the mistake 203.0.113.0/240 the slash is no path.
        if (prefix < 0 && (_text[end] != '/' || Digits(end + 1) == end + 1)
            && TryPath(start, end, network.ToString(IndicatorType.IPv4), hints))
            return true;
        return Add(IndicatorType.IPv4, start, end, network.ToString(IndicatorType.IPv4), hints);
    }

    /// <summary>Reads both ends of 203.0.113.5-203.0.113.9.</summary>
    private bool TryIPv4Range(int start, int end)
    {
        int dash = start;
        while (dash < end && _text[dash] != '-')
            dash++;
        return dash < end && IpNetwork.TryParseIPv4(_text.Slice(start, dash), fourParts: true, out _, out _)
            && IpNetwork.TryParseIPv4(_text.Slice(dash + 1, end), fourParts: true, out _, out _)
            && TryIPv4(start, dash) && TryIPv4(dash + 1, end);
    }

    /// <summary>Whether a word such as version, or a product as in Chrome/120.0.0.0, is in front of four numbers.</summary>
    private bool IsVersion(int start, int end)
    {
        if (VersionWords.Contains(WordBefore(start)) || IsVersionRange(start, end))
            return true;
        if (_text[start - 1] != '/' || !Ascii.IsLetterOrDigit(_text[start - 2]))
            return false;
        int begin = start - 1;
        while (start - begin < 16 && Ascii.IsLetterOrDigit(_text[begin - 1]))
            begin--;
        return _text.Slice(begin, start - 1).Any(Ascii.IsLetter) && _text.Slice(begin, start - 1).ToLowerInvariant() is not ("tcp" or "udp" or "ip" or "icmp" or "host" or "src" or "dst");
    }

    /// <summary>
    /// Advisories write "Server 11.2.0.4 and earlier" and "11.2.0.4 or later versions". Reports also write
    /// "connected to 203.0.113.5 and later to", so the words alone do not count.
    /// </summary>
    private bool IsVersionRange(int start, int end)
    {
        bool or = Follows(end, " or ");
        if (!or && !Follows(end, " and "))
            return false;
        end += or ? 4 : 5;
        if (VersionRanges.FirstOrDefault(word => Follows(end, word)) is not { } range)
            return false;
        end += range.Length;
        if (Follows(end, " version") || Follows(end, " release") || Follows(end, " build"))
            return true;
        if (_text[end] is not ('\0' or '.' or ',' or ';' or ':' or ')' or '\r' or '\n') && !Follows(end, " are "))
            return false;
        // The name of a product starts with a capital letter.
        int word = start - 1;
        while (start - word < 24 && Ascii.IsLetterOrDigit(_text[word - 1]))
            word--;
        return or || (_text[start - 1] == ' ' && _text[word] is >= 'A' and <= 'Z');
    }

    private bool Follows(int start, string words)
    {
        for (int i = 0; i < words.Length; i++)
            if ((_text[start + i] | 0x20) != words[i])
                return false;
        return true;
    }

    private bool TryName(int start, int end)
    {
        if (!TryDomain(start, end, email: false, out string name, out var hints))
            return false;
        hints |= Judge(start, end, name);
        return ((hints & Uncertain) == 0 || _includeUncertain || _text.Defanged(start, end).Strong) && TryPath(start, end, name, hints)
            || Add(IndicatorType.Domain, start, end, name, hints, 0, start, end);
    }

    /// <summary>Looks for signs of a file name, code or prose. Brackets around a dot count more than these signs.</summary>
    private IndicatorHints Judge(int start, int end, string name)
    {
        string[] labels = name.Split('.');
        char before = _text[start - 1];
        // setup.zip and archive.tar.zip, but not files.example.zip.
        if (FileExtensions.Contains(labels[^1]) && labels[0] != "www"
            && (labels.Length == 2 || labels[..^1].Any(static label => FileExtensions.Contains(label) || label.All(Ascii.IsDigit))))
            return IndicatorHints.LikelyFileName;
        // C:\Tools\command.com and /usr/lib/name, but not //name.
        if (before is '/' or '\\' && _text[start - 2] != before)
            return IndicatorHints.LikelyFileName;
        if (_text[end] == '(' || before is '$' or '#' || Products.Contains(name))
            return IndicatorHints.LikelyCodeOrProse;
        // System.IO, Paint.NET and "It ended.In 2024": people write a domain in one case or start it with a capital.
        string suffix = _text.Slice(end - labels[^1].Length < start ? start : end - labels[^1].Length, end);
        bool capital = suffix.Any(char.IsUpper);
        return capital && _text.Slice(start, end).Any(char.IsLower) ? IndicatorHints.LikelyCodeOrProse : 0;
    }
}

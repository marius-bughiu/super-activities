namespace Super.SecOps.Activities;

/// <summary>
/// An indicator and its place in the readable text. Scheme and host are empty ranges for kinds without them.
/// </summary>
internal sealed record Found(Indicator Indicator, int Start, int End, int SchemeEnd, int HostStart, int HostEnd);

/// <summary>
/// Finds indicators with hand-written scanners. Regular expressions that run in linear time need .NET 7, and
/// a time limit would let hostile text hide the indicators behind it. Each step has a fixed lookbehind or
/// uses every character once.
/// </summary>
internal sealed partial class IndicatorScanner
{
    private const IndicatorHints Uncertain = IndicatorHints.LikelyFileName | IndicatorHints.LikelyVersion | IndicatorHints.LikelyCodeOrProse;

    private readonly SourceText _text;
    private readonly PublicSuffixList _suffixes;
    private readonly bool _includeUncertain;
    private readonly bool _whole;
    private readonly List<Found> _found = [];

    private IndicatorScanner(SourceText text, PublicSuffixList suffixes, bool includeUncertain, bool whole) =>
        (_text, _suffixes, _includeUncertain, _whole) = (text, suffixes, includeUncertain, whole);

    /// <summary>
    /// Returns the indicators in the order of the text, without overlaps. A URL wins over the names, addresses
    /// and hashes inside it.
    /// </summary>
    internal static List<Found> Scan(SourceText text, PublicSuffixList suffixes, bool includeUncertain) =>
        new IndicatorScanner(text, suffixes, includeUncertain, whole: false).Run();

    /// <summary>Reads a text that must be one indicator as a whole. Surrounding white space is ignored.</summary>
    internal static Indicator? Classify(string value, PublicSuffixList suffixes) =>
        value.Length > SourceText.MaxLength ? null : ReadWhole(new SourceText(value.Trim()), suffixes)?.Indicator;

    /// <summary>Returns the normalized form of a text that is a URL or a host name as a whole, or null.</summary>
    internal static string? ReadUrl(string value, PublicSuffixList suffixes)
    {
        // Browsers ignore line breaks and tabs inside a URL and encode spaces.
        value = value.Trim().Replace("\r", "").Replace("\n", "").Replace("\t", "");
        if ((Classify(value, suffixes) ?? Classify(value.Replace(" ", "%20"), suffixes)) is not { } indicator)
            return null;
        string host = indicator.Type == IndicatorType.IPv6 ? $"[{indicator.Normalized}]" : indicator.Normalized;
        return indicator.Type switch
        {
            IndicatorType.Url => indicator.Normalized,
            IndicatorType.Domain or IndicatorType.IPv4 or IndicatorType.IPv6 when !host.Contains('/') => $"http://{host}/",
            _ => null
        };
    }

    /// <summary>Returns the indicator that fills the text. It can be uncertain, because its place says what it is.</summary>
    internal static Found? ReadWhole(SourceText text, PublicSuffixList suffixes)
    {
        bool words = text.Source.Any(char.IsWhiteSpace);
        var found = new IndicatorScanner(text, suffixes, includeUncertain: true, whole: !words).Run();
        return found.Count == 1 && found[0].Start == 0 && found[0].End == text.Length ? found[0] : null;
    }

    private List<Found> Run()
    {
        ScanUrls();
        if (_whole && _text[0] == '[' && TryHost(0, out int hostEnd, out string host, out var hints))
            TryPath(0, hostEnd, host, hints);
        ScanEmails();
        ScanIPv6();
        ScanNames();
        ScanTokens();
        _found.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        // A URL without a scheme is found last. It can contain emails, addresses and other URLs that were found before.
        int end = 0;
        _found.RemoveAll(one =>
        {
            if (one.Start < end)
                return true;
            end = one.End;
            return false;
        });
        return _found;
    }

    /// <summary>Adds an indicator unless it is probably something else. Returns true when its characters are used.</summary>
    private bool Add(IndicatorType type, int start, int end, string normalized, IndicatorHints hints,
        int schemeEnd = 0, int hostStart = 0, int hostEnd = 0)
    {
        var (defanged, strong) = _text.Defanged(start, end);
        // Nobody defangs a version number or a file that is not dangerous.
        if ((hints & Uncertain) != 0 && !strong && !_includeUncertain)
        {
            _text.Take(start, end);
            return true;
        }
        if (_text.HasHidden(start, end))
            hints |= IndicatorHints.HiddenCharacters;
        _found.Add(new Found(new Indicator
        {
            Type = type,
            Value = _text.Original(start, end),
            Normalized = normalized,
            Offset = _text.Offset(start),
            IsDefanged = defanged,
            Hints = hints
        }, start, end, schemeEnd, hostStart, hostEnd));
        _text.Take(start, end);
        return true;
    }

    /// <summary>Hashes, CVE identifiers and ATT&amp;CK techniques are runs of ASCII letters and digits.</summary>
    private void ScanTokens()
    {
        for (int start = 0; start < _text.Length; start++)
        {
            if (!Ascii.IsLetterOrDigit(_text[start]) || _text.IsTaken(start))
                continue;
            int end = start + 1;
            while (Ascii.IsLetterOrDigit(_text[end]) && !_text.IsTaken(end))
                end++;
            ReadToken(start, end);
            start = end;
        }
    }

    private void ReadToken(int start, int end)
    {
        int length = end - start;
        if (length is 32 or 40 or 64)
        {
            string hash = _text.Slice(start, end).ToLowerInvariant();
            // An identifier of 32 digits or a line of zeros is not a hash.
            if (hash.All(Ascii.IsHex) && !hash.All(Ascii.IsDigit) && hash.Distinct().Count() > 3)
                Add(length switch { 32 => IndicatorType.Md5, 40 => IndicatorType.Sha1, _ => IndicatorType.Sha256 }, start, end, hash,
                    length == 40 && WordBefore(start) is "commit" or "commits" or "revision" or "rev" or "git" ? IndicatorHints.LikelyCodeOrProse : 0);
        }
        else if (length == 3 && _text.Slice(start, end).Equals("CVE", StringComparison.OrdinalIgnoreCase)
            && IsDash(_text[end]) && !IsDash(_text[start - 1]))
        {
            int year = Digits(end + 1);
            int number = Digits(year + 1);
            // The CVE record format allows 4 to 19 digits and zeros only to fill up four. The program started in 1999.
            if (year == end + 5 && IsDash(_text[year]) && number - year - 1 is >= 4 and <= 19 and var digits
                && (digits == 4 || _text[year + 1] != '0') && !Ascii.IsLetterOrDigit(_text[number])
                && _text.Slice(end + 1, year) is var text && string.CompareOrdinal(text, "1999") >= 0 && text[0] is '1' or '2')
                Add(IndicatorType.Cve, start, number, $"CVE-{text}-{_text.Slice(year + 1, number)}", 0);
        }
        else if (length == 5 && (_text[start] == 'T' || (_whole && _text[start] == 't')) && Digits(start + 1) == end
            && _text[start + 1] is '0' or '1' && !IsDash(_text[start - 1]))
        {
            int sub = Digits(end + 1);
            bool hasSub = _text[end] == '.' && sub == end + 4 && !Ascii.IsLetter(_text[sub]);
            if (hasSub || !(_text[end] == '.' && sub > end + 1))
                Add(IndicatorType.AttackTechnique, start, hasSub ? sub : end, _text.Slice(start, hasSub ? sub : end).ToUpperInvariant(), 0);
        }
    }

    private static bool IsDash(char c) => c is '-' or '\u2012' or '\u2013' or '\u2212';

    private int Digits(int start)
    {
        while (Ascii.IsDigit(_text[start]))
            start++;
        return start;
    }

    /// <summary>Returns the word in front of a position in lower case, across a few separators.</summary>
    private string WordBefore(int start)
    {
        int end = start;
        while (start - end < 4 && _text[end - 1] is ' ' or ':' or '=' or '"' or '\'' or '`' or '#')
            end--;
        int begin = end;
        while (end - begin < 16 && Ascii.IsLetter(_text[begin - 1]))
            begin--;
        return begin == end ? "" : _text.Slice(begin, end).ToLowerInvariant();
    }
}

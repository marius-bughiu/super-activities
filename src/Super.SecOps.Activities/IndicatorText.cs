using System.Text;

namespace Super.SecOps.Activities;

/// <summary>Changes the indicators in a text and leaves everything else as it is.</summary>
internal static class IndicatorText
{
    /// <summary>
    /// Writes http as hxxp, dots as [.], the at sign as [@] and the colons of IPv6 addresses as [:].
    /// URLs inside the path or query of a URL change in the same way. Parts that are already defanged stay as they are.
    /// </summary>
    internal static string Defang(string text, PublicSuffixList suffixes, bool includeUncertain)
    {
        var (source, indicators) = Find(text, suffixes, includeUncertain);
        return Replace(source, indicators, (found, i) =>
        {
            if (source.IsDefanged(i))
                return null;
            char c = source[i];
            switch (found.Indicator.Type)
            {
                case IndicatorType.Url when i < found.SchemeEnd:
                    // Refang cannot restore the case of hTtp, so such a URL gets [:] instead.
                    return c is 't' or 'T' && IsPlainHttp(source, found) ? c == 't' ? "x" : "X" : null;
                case IndicatorType.Url when i == found.SchemeEnd && found.SchemeEnd != 0:
                    return IsPlainHttp(source, found) || source.Defanged(found.Start, found.SchemeEnd).Any ? null : $"[{source.Raw(i)}]";
                case IndicatorType.Url when i < found.HostStart || i >= found.HostEnd:
                    return !source.IsInner(i) ? null : c is 't' ? "x" : c is 'T' ? "X" : $"[{source.Raw(i)}]";
                case IndicatorType.Email when i < found.HostStart:
                    return null;
                case IndicatorType.Url or IndicatorType.Email or IndicatorType.Domain or IndicatorType.IPv4 or IndicatorType.IPv6:
                    bool isColon = c == ':' && (found.Indicator.Type == IndicatorType.IPv6 || source[found.HostEnd - 1] == ']');
                    return c is '.' or '@' || isColon ? $"[{source.Raw(i)}]" : null;
                default:
                    return null;
            }
        });
    }

    /// <summary>Restores the live form of every defanged indicator. Other brackets stay as they are.</summary>
    internal static string Refang(string text, PublicSuffixList suffixes)
    {
        var (source, indicators) = Find(text, suffixes, includeUncertain: true, SourceText.MaxDefanged);
        return Replace(source, indicators.Where(static found => found.Indicator.IsDefanged), (_, i) => !source.IsDefanged(i) ? null
            : source.Raw(i) is ['[', >= '\u0080', ']'] raw ? raw[1].ToString() // A full-width dot stays one.
            : source[i].ToString());
    }

    // A cell with nothing but setup.zip is a domain. In a sentence it is a file.
    private static (SourceText, List<Found>) Find(string text, PublicSuffixList suffixes, bool includeUncertain, int maxSource = SourceText.MaxSource)
    {
        var source = new SourceText(text, maxSource);
        if (!text.Any(char.IsWhiteSpace))
        {
            if (IndicatorScanner.ReadWhole(source, suffixes) is { } whole)
                return (source, [whole]);
            // The attempt has marked characters as used.
            source = new SourceText(text, maxSource);
        }
        return (source, IndicatorScanner.Scan(source, suffixes, includeUncertain));
    }

    private static bool IsPlainHttp(SourceText source, Found found) =>
        found.SchemeEnd != 0 && UrlForm.IsPlainHttp(source.Original(found.Start, found.SchemeEnd));

    private static string Replace(SourceText source, IEnumerable<Found> indicators, Func<Found, int, string?> replace)
    {
        var output = new StringBuilder(source.Source.Length + 64);
        int copied = 0;
        foreach (var found in indicators)
        {
            int offset = found.Indicator.Offset;
            output.Append(source.Source, copied, offset - copied);
            source.Rewrite(output, found.Start, found.End, i => replace(found, i));
            copied = offset + found.Indicator.Value.Length;
        }
        return output.Append(source.Source, copied, source.Source.Length - copied).ToString();
    }
}

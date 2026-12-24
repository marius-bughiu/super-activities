namespace Super.SecOps.Activities;

internal sealed partial class IndicatorScanner
{
    /// <summary>
    /// Reads a value whose source says what it is, such as an object in a STIX bundle. Only running text needs
    /// guesses. Here the domain T1566 is no technique and a hash can have digits only. Feeds also declare an
    /// address as a domain or the other way round. Such a value counts as what it is.
    /// </summary>
    internal static Indicator? Read(IndicatorType type, string value, PublicSuffixList suffixes)
    {
        value = value.Trim();
        if (value.Length > SourceText.MaxLength)
            return null;
        var found = type switch
        {
            IndicatorType.Domain => ReadDomain(value, suffixes),
            IndicatorType.Email => ReadEmail(value, suffixes),
            IndicatorType.Url => ReadUrl(value, suffixes),
            IndicatorType.Md5 => ReadHash(type, value, 32),
            IndicatorType.Sha1 => ReadHash(type, value, 40),
            IndicatorType.Sha256 => ReadHash(type, value, 64),
            _ => null
        } ?? Classify(value, suffixes);
        return found is not null && (found.Type == type || IsNetwork(found.Type) && IsNetwork(type)) ? found with { Value = value } : null;
    }

    private static bool IsNetwork(IndicatorType type) =>
        type is IndicatorType.IPv4 or IndicatorType.IPv6 or IndicatorType.Domain or IndicatorType.Url or IndicatorType.Email;

    /// <summary>Reads a text that is a URL or a host as a whole. A host becomes the URL of its start page.</summary>
    internal static Indicator? ReadUrl(string value, PublicSuffixList suffixes)
    {
        // Browsers ignore line breaks and tabs inside a URL and encode spaces.
        value = value.Trim().Replace("\r", "").Replace("\n", "").Replace("\t", "");
        if ((Classify(value, suffixes) ?? Classify(value.Replace(" ", "%20"), suffixes)) is not { } found)
            return null;
        if (found.Type == IndicatorType.Url)
            return found;
        if (found.Type is not (IndicatorType.Domain or IndicatorType.IPv4 or IndicatorType.IPv6) || found.Normalized.Contains('/'))
            return null;
        string host = found.Type == IndicatorType.IPv6 ? $"[{found.Normalized}]" : found.Normalized;
        return found with { Type = IndicatorType.Url, Normalized = $"http://{host}/", Hints = found.Hints | IndicatorHints.AssumedScheme };
    }

    private static Indicator? ReadDomain(string value, PublicSuffixList suffixes)
    {
        var text = new SourceText(value);
        return ReadName(text, 0, suffixes, out var hints) is { } name ? Declared(IndicatorType.Domain, text, name, hints) : null;
    }

    private static Indicator? ReadEmail(string value, PublicSuffixList suffixes)
    {
        var text = new SourceText(value);
        int at = text.Slice(0, text.Length).LastIndexOf('@');
        if (at is < 1 or > MaxLocalPart || ReadName(text, at + 1, suffixes, out var hints) is not { } domain)
            return null;
        string user = text.Slice(0, at).ToLowerInvariant();
        return IsMailbox(user) ? Declared(IndicatorType.Email, text, $"{user}@{domain}", hints) : null;
    }

    /// <summary>
    /// Whether a text can stand in front of the at sign. RFC 5322 allows no dot at the ends and no two in a row. Mailing
    /// lists put the address of the reader in front, as in bounce+ana=example.com@list.example. The form with
    /// quotation marks is not supported.
    /// </summary>
    private static bool IsMailbox(string user)
    {
        if (user.Length == 0 || user[0] == '.' || user[^1] == '.' || user.Contains("..", StringComparison.Ordinal))
            return false;
        foreach (char c in user)
            if (c < 128 ? !Ascii.IsLetterOrDigit(c) && !".!#$%&'*+-/=?^_`{|}~".Contains(c) : char.IsWhiteSpace(c) || char.IsControl(c))
                return false;
        return true;
    }

    /// <summary>Returns the ASCII form of a name that can have a single label. A suffix such as co.uk belongs to nobody.</summary>
    private static string? ReadName(SourceText text, int start, PublicSuffixList suffixes, out IndicatorHints hints)
    {
        if (HostName.Normalize(text.Slice(start, text.Length), out hints) is not { } name || EndsInNumber(name))
            return null;
        if (!suffixes.IsListed(name))
            hints |= (hints & IndicatorHints.NonPublicHost) == 0 ? IndicatorHints.UnlistedSuffix : 0;
        else if (suffixes.RegistrableDomain(name, includePrivate: false) is null)
            return null;
        return name;
    }

    private static Indicator? ReadHash(IndicatorType type, string value, int length) =>
        value.Length == length && value.All(Ascii.IsHex) ? new Indicator { Type = type, Normalized = value.ToLowerInvariant() } : null;

    private static Indicator Declared(IndicatorType type, SourceText text, string normalized, IndicatorHints hints) => new()
    {
        Type = type,
        Normalized = normalized,
        IsDefanged = text.Defanged(0, text.Length).Any,
        Hints = hints | (text.HasHidden(0, text.Length) ? IndicatorHints.HiddenCharacters : 0)
    };
}

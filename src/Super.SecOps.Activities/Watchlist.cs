namespace Super.SecOps.Activities;

/// <summary>
/// A list of known indicators. Finding one takes the same time for ten entries and for a million, apart from
/// one lookup for each range size in the list.
/// </summary>
internal sealed class Watchlist
{
    private readonly record struct Entry(string Text, int Index);

    private readonly Dictionary<(IndicatorType, string), Entry> _values = [];
    private readonly Dictionary<IpNetwork, Entry> _networks = [];
    private readonly SortedSet<int> _prefixes = new(Comparer<int>.Create(static (left, right) => right.CompareTo(left)));
    private readonly Dictionary<string, Entry> _wildcards = new(StringComparer.Ordinal);
    private readonly bool _includeSubdomains;

    internal Watchlist(bool includeSubdomains) => _includeSubdomains = includeSubdomains;

    /// <summary>Adds an entry. The first of two equal entries is reported. Returns false for a text that is no indicator.</summary>
    internal bool Add(object item, int index)
    {
        if (item is string text && text.Length <= SourceText.MaxLength && text.Contains('*')
            && new SourceText(text.Trim()) is var source && source[0] == '*' && source[1] == '.')
        {
            // The rest can be a single label, as in *.zip.
            if (HostName.ToAscii(source.Slice(2, source.Length)) is not { } parent)
                return false;
            _wildcards.TryAdd(parent, new(text, index));
            return true;
        }
        if ((item as Indicator ?? IndicatorScanner.Classify((string)item, PublicSuffixList.Bundled)) is not { } indicator)
            return false;
        var entry = new Entry(item as string ?? indicator.Value, index);
        if (TryNetwork(indicator.Type, indicator.Normalized, out var network))
        {
            _networks.TryAdd(network, entry);
            _prefixes.Add(network.Prefix);
        }
        else
        {
            _values.TryAdd((indicator.Type, indicator.Normalized), entry);
            if (_includeSubdomains && indicator.Type == IndicatorType.Domain)
                _wildcards.TryAdd(indicator.Normalized, entry);
        }
        return true;
    }

    /// <summary>
    /// Finds the most specific entry: the value itself, then the host of a URL or email address, then a
    /// surrounding range or parent domain.
    /// </summary>
    internal IndicatorMatch? Find(Indicator indicator)
    {
        string value = indicator.Normalized;
        var entry = Find(indicator.Type, value) ?? indicator.Type switch
        {
            IndicatorType.Url => FindHost(UrlForm.HostOf(value)),
            IndicatorType.Email => FindHost(value[(value.LastIndexOf('@') + 1)..]),
            _ => null
        };
        return entry is { } found ? new IndicatorMatch { Indicator = indicator, Entry = found.Text, EntryIndex = found.Index } : null;
    }

    private Entry? FindHost(string host) =>
        host.StartsWith('[') ? Find(IndicatorType.IPv6, host[1..^1])
        : IpNetwork.TryParseIPv4(host, fourParts: true, out _, out _) ? Find(IndicatorType.IPv4, host)
        : Find(IndicatorType.Domain, host);

    private Entry? Find(IndicatorType type, string value)
    {
        if (TryNetwork(type, value, out var network))
        {
            // An IPv4 address is stored as ::ffff:0:0/96, but ::/0 in a list does not mean IPv4.
            int smallest = type == IndicatorType.IPv4 ? 96 : 0;
            foreach (int prefix in _prefixes)
                if (prefix <= network.Prefix && prefix >= smallest && _networks.TryGetValue(network.Truncate(prefix), out var range))
                    return range;
            return null;
        }
        if (_values.TryGetValue((type, value), out var entry))
            return entry;
        if (type == IndicatorType.Domain)
            for (int dot = value.IndexOf('.'); dot >= 0; dot = value.IndexOf('.', dot + 1))
                if (_wildcards.TryGetValue(value[(dot + 1)..], out entry))
                    return entry;
        return null;
    }

    private static bool TryNetwork(IndicatorType type, string value, out IpNetwork network)
    {
        network = default;
        if (type is not (IndicatorType.IPv4 or IndicatorType.IPv6))
            return false;
        int slash = value.IndexOf('/');
        string address = slash < 0 ? value : value[..slash];
        int prefix = -1;
        if (slash >= 0 && !int.TryParse(value.AsSpan(slash + 1), out prefix))
            return false;
        if (type == IndicatorType.IPv6)
            return prefix <= 128 && IpNetwork.TryParseIPv6(address, prefix < 0 ? 128 : prefix, out network);
        if (prefix > 32 || !IpNetwork.TryParseIPv4(address, fourParts: true, out uint v4, out _))
            return false;
        network = IpNetwork.FromIPv4(v4, prefix < 0 ? 32 : prefix);
        return true;
    }
}

namespace Super.Cli.Dependencies;

/// <summary>Finds package IDs that are easy to confuse with a well-known one.</summary>
internal sealed class IdCheck
{
    private readonly HashSet<string> _known;
    private readonly (string Id, string Key)[] _keys;

    internal IdCheck(IEnumerable<string> more)
    {
        _known = Policy.Resource("known-ids.txt").Split('\n').Select(line => line.Trim())
            .Where(line => line.Length > 0 && line[0] != '#').Concat(more).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _keys = _known.Select(id => (id, Key(id))).Where(entry => entry.Item2.Length >= 8).ToArray();
    }

    /// <summary>The well-known ID that this one resembles, or null.</summary>
    internal string? Imitates(string id)
    {
        if (_known.Contains(id)) return null;
        string key = Key(id);
        return _keys.FirstOrDefault(entry => Close(entry.Key, key)).Id;
    }

    // Separators and letters that look like digits are the easiest places to hide a difference.
    private static string Key(string id) =>
        new(id.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).Select(c => c switch { '0' => 'o', '1' => 'l', _ => c }).ToArray());

    /// <summary>Equal, or one letter added, dropped, replaced or swapped with its neighbor.</summary>
    private static bool Close(string left, string right)
    {
        if (Math.Abs(left.Length - right.Length) > 1) return false;
        int start = 0, end = 0, shorter = Math.Min(left.Length, right.Length);
        while (start < shorter && left[start] == right[start]) start++;
        while (end < shorter - start && left[^(end + 1)] == right[^(end + 1)]) end++;
        string a = left[start..^end], b = right[start..^end];
        // Names of one family often differ in a number, such as V2 and V3.
        if (a.Length == 1 && b.Length == 1) return !(char.IsAsciiDigit(a[0]) && char.IsAsciiDigit(b[0]));
        return a.Length + b.Length <= 1 || a.Length == 2 && b.Length == 2 && a[0] == b[1] && a[1] == b[0];
    }
}

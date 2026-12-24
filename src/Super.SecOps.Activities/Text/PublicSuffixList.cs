using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;

namespace Super.SecOps.Activities;

/// <summary>
/// The Public Suffix List, which tells where a registered domain starts. The package has a copy of the list.
/// A project can use a newer file. See https://github.com/publicsuffix/list/wiki/Format.
/// </summary>
internal sealed class PublicSuffixList
{
    internal const string Resource = "Super.SecOps.Activities.Data.public_suffix_list.dat";
    private const long MaxFileSize = 10_000_000;

    // A rule belongs to registries (ICANN) or to companies such as hosting providers (private).
    [Flags]
    private enum Rules : byte { Icann = 1, IcannWildcard = 2, IcannException = 4, Private = 8, PrivateWildcard = 16, PrivateException = 32 }

    private static readonly Lazy<PublicSuffixList> BundledList = new(static () =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource)!;
        using var reader = new StreamReader(stream);
        return new PublicSuffixList(reader);
    });
    private static readonly ConcurrentDictionary<string, (DateTime Written, long Length, PublicSuffixList List)> Files = new();

    private readonly Dictionary<string, Rules> _rules = new(12_000, StringComparer.Ordinal);

    internal static PublicSuffixList Bundled => BundledList.Value;

    /// <summary>Loads a local copy of the list, or the bundled one without a path. A changed file is read again.</summary>
    internal static PublicSuffixList Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Bundled;
        var file = new FileInfo(path);
        if (!file.Exists)
            throw new FileNotFoundException("The Public Suffix List file does not exist.", file.FullName);
        if (file.Length > MaxFileSize)
            throw new InvalidDataException($"The Public Suffix List file is larger than {MaxFileSize} bytes.");
        var (written, length) = (file.LastWriteTimeUtc, file.Length);
        if (Files.TryGetValue(file.FullName, out var known) && known.Written == written && known.Length == length)
            return known.List;
        using var reader = file.OpenText();
        var list = new PublicSuffixList(reader);
        Files[file.FullName] = (written, length, list);
        return list;
    }

    internal PublicSuffixList(TextReader reader)
    {
        var section = (Plain: Rules.Icann, Open: false);
        int ended = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                if (line.Contains("===BEGIN ", StringComparison.Ordinal))
                    section = (line.Contains("PRIVATE", StringComparison.Ordinal) ? Rules.Private : Rules.Icann, true);
                else if (line.Contains("===END ", StringComparison.Ordinal))
                    (section.Open, ended) = (false, ended + 1);
                continue;
            }
            // A rule ends at the first white space.
            string rule = line.Split((char[]?)null, 2)[0];
            if (rule.Length == 0 || !section.Open)
                continue;
            var kind = section.Plain;
            if (rule[0] == '!')
                (rule, kind) = (rule[1..], (Rules)((byte)kind << 2));
            else if (rule.StartsWith("*.", StringComparison.Ordinal))
                (rule, kind) = (rule[2..], (Rules)((byte)kind << 1));
            if (HostName.ToAscii(rule) is { } name)
                _rules[name] = _rules.GetValueOrDefault(name) | kind;
        }
        // A download that stopped early would treat real domains as unknown.
        if (ended != 2 || _rules.Count < 1000)
            throw new InvalidDataException("The file is not a complete Public Suffix List. Download it from https://publicsuffix.org/list/public_suffix_list.dat.");
    }

    internal int Count => _rules.Count;

    /// <summary>Whether a registry's rule covers the name. The default rule for unknown suffixes does not count.</summary>
    internal bool IsListed(string asciiName) => SuffixLabels(asciiName, includePrivate: false).Listed;

    /// <summary>
    /// The name that somebody registered, such as example.co.uk for www.example.co.uk. Null when the name is
    /// itself a suffix. Private rules make every customer of a hosting provider a separate owner.
    /// </summary>
    internal string? RegistrableDomain(string asciiName, bool includePrivate)
    {
        int labels = SuffixLabels(asciiName, includePrivate).Labels + 1;
        int at = asciiName.Length;
        while (labels > 0 && at >= 0)
        {
            at = at == 0 ? -1 : asciiName.LastIndexOf('.', at - 1);
            labels--;
        }
        return labels > 0 ? null : asciiName[(at + 1)..];
    }

    private (int Labels, bool Listed) SuffixLabels(string name, bool includePrivate)
    {
        var (plain, wildcard, exception) = includePrivate
            ? (Rules.Icann | Rules.Private, Rules.IcannWildcard | Rules.PrivateWildcard, Rules.IcannException | Rules.PrivateException)
            : (Rules.Icann, Rules.IcannWildcard, Rules.IcannException);
        var (longest, listed) = (1, false);
        int labels = 1;
        for (int at = name.LastIndexOf('.'); ; labels++)
        {
            string suffix = name[(at + 1)..];
            var rules = _rules.GetValueOrDefault(suffix);
            if ((rules & exception) != 0)
                return (labels - 1, true);
            if ((rules & plain) != 0)
                (longest, listed) = (Math.Max(longest, labels), true);
            if (at < 0)
                return (longest, listed);
            if ((rules & wildcard) != 0)
                (longest, listed) = (labels + 1, true);
            at = at == 0 ? -1 : name.LastIndexOf('.', at - 1);
        }
    }
}

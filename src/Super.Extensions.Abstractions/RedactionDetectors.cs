using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Super.Shared;

namespace Super.Extensions;

/// <summary>A range of UTF-16 code units in the supplied text. The range retains no input data.</summary>
[Experimental("SUPEREXP001")]
public readonly record struct RedactionMatch(string Detector, int Index, int Length)
{
    /// <summary>
    /// Replacement for this range in the original <paramref name="text"/>. Only a confirmed card
    /// number retains any characters, namely its first six and last four digits.
    /// </summary>
    public string Mask(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Detector != "card" || Index < 0 || Length < 12 || Length > RedactionDetectors.MaxTextLength
            || Index > text.Length - Length)
            return "[redacted]";

        var value = text.AsSpan(Index, Length);
        if (RedactionDetectors.CardLength(value) != Length)
            return "[redacted]";

        Span<char> digits = stackalloc char[19];
        int count = 0;
        foreach (char c in value)
            if (c is >= '0' and <= '9')
                digits[count++] = c;
        digits[6..(count - 4)].Fill('*');
        return new string(digits[..count]);
    }
}

/// <summary>Finds sensitive ranges without retaining the supplied text.</summary>
[Experimental("SUPEREXP001")]
public interface IRedactionDetector
{
    /// <summary>Returns matched ranges or an empty list when no sensitive data was identified.</summary>
    IReadOnlyList<RedactionMatch> Find(string text);
}

/// <summary>
/// Reusable, offline detection of common sensitive values. These heuristics cannot identify
/// arbitrary credentials or personal data. Prefer an explicit allow-list for regulated values.
/// </summary>
[Experimental("SUPEREXP001")]
public sealed class RedactionDetectors : IRedactionDetector
{
    internal const int MaxTextLength = 1_000_000;
    private const int MaxMatches = 256;
    private static readonly Regex LineEscape = new(@"\\[bfnrt]", RegexOptions.CultureInvariant);
    private const string EmptyGuid = "00000000-0000-0000-0000-000000000000";
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);
    private static readonly (char Mark, (SecretFormat Format, Regex Pattern)[] Formats)[] BuiltIns = Build(Timeout);

    // Super.Governance.Activities reports the same formats at design time. Every name and value of
    // an event passes through here. Grouping by Mark leaves only a few searches for ordinary text.
    private static (char Mark, (SecretFormat Format, Regex Pattern)[] Formats)[] Build(TimeSpan timeout) => SecretFormats.All
        .Prepend(new("email", "email address", '@', ["@"], @"(?<![\p{L}\p{N}._%+'-])[\p{L}\p{N}._%+'-]+@[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+"))
        .GroupBy(static format => format.Mark, format => (format, Create(format.Broad ?? format.Strict, timeout)))
        .Select(static group => (group.Key, group.ToArray())).ToArray();

    private readonly (string Name, Regex Pattern)[] _custom;
    private readonly HashSet<string>? _selected;
    private readonly (char Mark, (SecretFormat Format, Regex Pattern)[] Formats)[] _builtIns = BuiltIns;

    /// <summary>Names of the built-in detectors, as they appear in <see cref="RedactionMatch.Detector"/>.</summary>
    public static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(BuiltIns.SelectMany(static group => group.Formats)
        .Select(static one => one.Format.Detector).Prepend("iban").Prepend("card").Distinct().ToArray());

    /// <summary>Built-in detectors without additional patterns.</summary>
    public static RedactionDetectors Default { get; } = new();

    /// <summary>
    /// Adds up to eight .NET regular expressions of at most 512 characters each. Use patterns
    /// from a trusted source that consume the entire value to withhold. IDs start at regex-1.
    /// </summary>
    /// <exception cref="ArgumentException">A pattern is invalid or exceeds these limits.</exception>
    public RedactionDetectors(IEnumerable<string>? patterns = null) : this(patterns, Timeout) { }

    private RedactionDetectors(IEnumerable<string>? patterns, TimeSpan timeout)
    {
        if (patterns is null)
        {
            _custom = [];
            return;
        }

        var custom = new List<(string, Regex)>();
        foreach (var pattern in patterns)
        {
            if (custom.Count == 8 || string.IsNullOrWhiteSpace(pattern) || pattern.Length > 512)
                throw new ArgumentException("Supply at most eight nonempty patterns of up to 512 characters.", nameof(patterns));
            Regex regex;
            try
            {
                regex = Create(pattern, timeout);
            }
            catch (ArgumentException)
            {
                // Regex parse exceptions can contain the pattern itself.
                throw new ArgumentException("Invalid redaction pattern.", nameof(patterns));
            }
            custom.Add(($"regex-{custom.Count + 1}", regex));
        }
        _custom = custom.ToArray();
    }

    /// <summary>
    /// Uses only the built-in detectors in <paramref name="names"/>, together with every additional pattern.
    /// </summary>
    /// <exception cref="ArgumentException">A name is not in <see cref="Names"/>, or a pattern is not accepted.</exception>
    public RedactionDetectors(IEnumerable<string>? patterns, IEnumerable<string> names)
        : this(patterns, names ?? throw new ArgumentNullException(nameof(names)), Timeout) { }

    /// <summary>
    /// Uses the built-in detectors in <paramref name="names"/>, or all of them for null, with a different time limit.
    /// The other constructors allow 50 ms for each regular expression operation, which suits telemetry. A long
    /// document on a busy computer needs more time. Create an instance once and reuse it.
    /// </summary>
    /// <exception cref="ArgumentException">A name is not in <see cref="Names"/>, or a pattern is not accepted.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The time limit is not positive.</exception>
    public RedactionDetectors(IEnumerable<string>? patterns, IEnumerable<string>? names, TimeSpan timeout)
        : this(patterns, timeout > TimeSpan.Zero ? timeout : throw new ArgumentOutOfRangeException(nameof(timeout)))
    {
        if (timeout != Timeout) _builtIns = Build(timeout);
        if (names == null) return;
        _selected = new(names, StringComparer.Ordinal);
        // A misspelled name would leave data unprotected without any sign of it.
        if (!_selected.IsSubsetOf(Names))
            throw new ArgumentException($"Use only these detector names: {string.Join(", ", Names)}.", nameof(names));
    }

    private bool Uses(string name) => _selected?.Contains(name) != false;

    private static Regex Create(string pattern, TimeSpan timeout) => new(pattern, RegexOptions.CultureInvariant, timeout);

    /// <summary>
    /// Returns ordered, non-overlapping matches. Intersecting matches become one fully masked
    /// range. A timeout, zero-width pattern match, input over 1,000,000 characters or more
    /// than 256 candidates yields a single whole-input match named limit.
    /// </summary>
    public IReadOnlyList<RedactionMatch> Find(string text) => Find(text, CancellationToken.None);

    /// <summary>
    /// As <see cref="Find(string)"/>, with one limit for several texts. The token is checked at the start and before
    /// each regular expression operation, so a search ends at most one operation later.
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public IReadOnlyList<RedactionMatch> Find(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();
        return Find(text, new End(cancellationToken, long.MaxValue));
    }

    /// <summary>
    /// As <see cref="Find(string)"/>, with a time limit for the whole search. After it the whole text is one match named
    /// limit. A text can have many matches, and each regular expression operation has only its own limit. The time is
    /// checked before each of them, so a search ends at most one operation later. Without any time left, only a text
    /// that needs no regular expression is checked.
    /// </summary>
    public IReadOnlyList<RedactionMatch> Find(string text, TimeSpan timeLimit)
    {
        ArgumentNullException.ThrowIfNull(text);
        double ticks = timeLimit.TotalSeconds * Stopwatch.Frequency;
        return Find(text, new End(default, ticks < long.MaxValue / 2 ? Stopwatch.GetTimestamp() + (long)ticks : long.MaxValue));
    }

    /// <summary>When a search stops early, with an exception after a cancellation or without a result after the time.</summary>
    /// <param name="Token">Throws.</param>
    /// <param name="Time">A timestamp of <see cref="Stopwatch"/>, or the largest number for no limit.</param>
    private readonly record struct End(CancellationToken Token, long Time)
    {
        internal bool HasCome()
        {
            Token.ThrowIfCancellationRequested();
            return Time != long.MaxValue && Stopwatch.GetTimestamp() >= Time;
        }
    }

    private IReadOnlyList<RedactionMatch> Find(string text, End end)
    {
        if (text.Length > MaxTextLength)
            return Limit(text);

        List<RedactionMatch>? hits = null;
        try
        {
            if (!Scan(text, ref hits, end))
                return Limit(text);
            // In JSON and log lines a value can follow \n or \t. The letter must not look like a part of it.
            if (text.Contains('\\') && LineEscape.Replace(text, "\n\n") is var spaced && !ReferenceEquals(spaced, text))
            {
                List<RedactionMatch>? more = null;
                if (!Scan(spaced, ref more, end))
                    return Limit(text);
                if (more != null)
                    hits = hits == null ? more : hits.Union(more).ToList();
                if (hits?.Count > MaxMatches)
                    return Limit(text);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // The exception contains the original input. Never pass it to the caller.
            return Limit(text);
        }

        return hits is null ? Array.Empty<RedactionMatch>() : Merge(hits);
    }

    // False if the text has too many candidates, a pattern matches without a character or the time is over.
    private bool Scan(string text, ref List<RedactionMatch>? hits, End end)
    {
        // Only digits or letters start candidates. Even a long separator run is
        // visited from at most the preceding 19 card digits or 34 IBAN characters.
        // Both scans record an end offset only after a non-separator.
        for (int i = 0; i <= text.Length - 12; i++)
        {
            var tail = text.AsSpan(i);
            int length = 0;
            bool card = Digit(tail[0]);
            if (card && (i == 0 || !Digit(text[i - 1])))
            {
                // Every all-zero group passes Luhn. Skip only the canonical empty
                // GUID token here, leaving the full input available to regex rules.
                if (tail[0] == '0' && tail.StartsWith(EmptyGuid, StringComparison.Ordinal)
                    && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                    && (tail.Length == EmptyGuid.Length || !char.IsLetterOrDigit(tail[EmptyGuid.Length])))
                {
                    i += EmptyGuid.Length - 1;
                    continue;
                }
                length = CardLength(tail);
            }
            // Only a new token can begin an IBAN. Otherwise long IDs get many
            // independent attempts to pass MOD 97 on an arbitrary suffix.
            else if (!card && Digit(tail[2]) && Digit(tail[3]) && Letter(tail[0]) && Letter(tail[1])
                && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
                length = IbanLength(tail);
            if (length == 0 || !Uses(card ? "card" : "iban"))
                continue;
            (hits ??= []).Add(new(card ? "card" : "iban", i, length));
            if (hits.Count > MaxMatches)
                return false;
        }

        foreach (var (mark, formats) in _builtIns)
        {
            if (!text.Contains(mark))
                continue;
            foreach (var (format, pattern) in formats)
                if (Uses(format.Detector) && format.MayMatch(text) &&
                    !Collect(text, format.Detector, pattern, SecretFormat.Secret, ref hits, end))
                    return false;
        }
        foreach (var (name, pattern) in _custom)
            if (!Collect(text, name, pattern, static match => match, ref hits, end))
                return false;
        return true;
    }

    private static RedactionMatch[] Limit(string text) => [new("limit", 0, text.Length)];

    private static bool Collect(string text, string name, Regex pattern, Func<Match, Capture> secret,
        ref List<RedactionMatch>? hits, End end)
    {
        if (end.HasCome())
            return false;
        for (var match = pattern.Match(text); match.Success; match = match.NextMatch())
        {
            if (end.HasCome() || match.Length == 0 || hits?.Count == MaxMatches)
                return false;
            var range = secret(match);
            int start = range.Index, stop = start + range.Length;
            // A custom pattern can match half of an emoji. The other half alone would be no valid text.
            if (SplitsPair(text, start))
                start--;
            if (SplitsPair(text, stop))
                stop++;
            (hits ??= []).Add(new(name, start, stop - start));
        }
        return true;
    }

    private static bool SplitsPair(string text, int index) => index > 0 && index < text.Length && char.IsSurrogatePair(text[index - 1], text[index]);

    private static List<RedactionMatch> Merge(List<RedactionMatch> hits)
    {
        hits.Sort(static (a, b) => a.Index == b.Index ? b.Length.CompareTo(a.Length) : a.Index.CompareTo(b.Index));
        int last = 0;
        for (int i = 1; i < hits.Count; i++)
        {
            var prior = hits[last];
            var next = hits[i];
            int end = prior.Index + prior.Length;
            if (next.Index < end)
            {
                // A grouped card can have a shorter suffix that also passes Luhn. A mail address after \n is
                // found with and without the "n".
                if (prior.Detector == next.Detector && next.Index + next.Length <= end)
                    continue;
                // A custom pattern may cover even the visible digits of a card.
                int length = Math.Max(end, next.Index + next.Length) - prior.Index;
                hits[last] = new("overlap", prior.Index, length);
            }
            else
                hits[++last] = next;
        }
        hits.RemoveRange(last + 1, hits.Count - last - 1);
        return hits;
    }

    private static bool Digit(char c) => c is >= '0' and <= '9';
    private static bool Letter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    private static bool Space(char c) => c is ' ' or '\u00A0' or '\u202F';

    // Luhn doubles every second digit from the right. Track both parities so grouped
    // numbers can be checked at each word boundary without rescanning their digits.
    internal static int CardLength(ReadOnlySpan<char> value)
    {
        int digits = 0, even = 0, odd = 0, length = 0;
        for (int i = 0; i < value.Length && digits < 19; i++)
        {
            char c = value[i];
            if (digits > 0 && (Space(c) || c == '-'))
                continue;
            if (!Digit(c))
                break;

            int d = c - '0';
            int twice = d * 2 - (d > 4 ? 9 : 0);
            even += digits % 2 == 0 ? twice : d;
            odd += digits % 2 == 0 ? d : twice;
            digits++;
            if (digits >= 12 && (i + 1 == value.Length || !Digit(value[i + 1]))
                && (digits % 2 == 0 ? even : odd) % 10 == 0)
                length = i + 1;
        }
        return length;
    }

    // MOD 97-10 moves the two country letters and check digits to the end. Expand
    // letters to 10..35 and keep only the remainder. No country registry is required.
    private static int IbanLength(ReadOnlySpan<char> value)
    {
        static int Code(char c) => char.ToUpperInvariant(c) - 'A' + 10;
        int header = Code(value[0]) * 10000 + Code(value[1]) * 100 + (value[2] - '0') * 10 + value[3] - '0';
        int count = 4, remainder = 0, length = 0;
        for (int i = 4; i < value.Length && count < 34; i++)
        {
            char c = value[i];
            if (Space(c))
                continue;
            if (Digit(c))
                remainder = (remainder * 10 + c - '0') % 97;
            else if (Letter(c))
                remainder = (remainder * 100 + Code(c)) % 97;
            else
                break;
            count++;
            if (count >= 15 && (i + 1 == value.Length || !char.IsLetterOrDigit(value[i + 1]))
                && (remainder * 1_000_000 + header) % 97 == 1)
                length = i + 1;
        }
        return length;
    }
}

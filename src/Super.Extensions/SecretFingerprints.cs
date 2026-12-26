using System.Activities;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Super.Extensions;

#pragma warning disable SUPEREXP001
/// <summary>
/// The secret values that one workflow has read, as keyed hashes with their length. The key is random and never leaves
/// this object, so two runs cannot compare or share values. Without a secret there is no key and nothing is searched.
/// </summary>
internal sealed class SecretFingerprints
{
    internal const string Detector = "secret", Marker = "[redacted:secret]";
    /// <summary>A shorter value would hide unrelated text, such as "7" or "admin".</summary>
    internal const int MinLength = 8;
    internal const int MaxValues = 256;
    private const int MaxPlaces = 16;
    /// <summary>A longer text is withheld without a search.</summary>
    internal const int MaxTextLength = 1_000_000;

    /// <summary>The argument that the current thread filters, for the warning.</summary>
    [ThreadStatic] internal static (Activity Activity, string Name)? Place;

    // A search reads one of these arrays without a lock. A new value replaces the array.
    private volatile Group[] _groups = [];
    private readonly object _gate = new();
    private readonly List<byte[]> _order = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _pending = new();
    private byte[]? _key;
    private ulong _base;

    /// <summary>All values of one length. <paramref name="Leaving"/> removes the character that leaves the window.</summary>
    private sealed record Group(int Length, ulong Leaving, Entry[] Entries);
    /// <summary>
    /// One spelling of a value. Hint is only 20 bits of a rolling hash. It selects the places that are worth an HMAC and
    /// is too short to calculate the value from it.
    /// </summary>
    private sealed record Entry(uint Hint, byte[] Hash, byte[] Value);

    internal bool IsEmpty => _groups.Length == 0;

    /// <summary>The number of changes. A text that was checked at an older number can repeat a newer value.</summary>
    internal int Generation => Volatile.Read(ref _generation);
    private int _generation;

    /// <summary>Whether older values had to make room for newer ones.</summary>
    internal bool Overflowed { get; private set; }

    /// <summary>Remember a String, a SecureString or the password of a NetworkCredential. Other values are ignored.</summary>
    internal void Add(object? value)
    {
        string? text = value switch
        {
            string plain => plain,
            SecureString secure when secure.Length >= MinLength => new NetworkCredential(string.Empty, secure).Password,
            NetworkCredential credential => credential.Password,
            _ => null
        };
        if (text is not { Length: >= MinLength } || string.IsNullOrWhiteSpace(text)) return;

        lock (_gate)
        {
            if (_key == null)
            {
                Span<byte> number = stackalloc byte[sizeof(ulong)];
                RandomNumberGenerator.Fill(number);
                _base = MemoryMarshal.Read<ulong>(number) | 1;
                _key = RandomNumberGenerator.GetBytes(32);
            }
            var id = Hash(text);
            int place = _order.FindIndex(known => known.AsSpan().SequenceEqual(id));
            if (place >= 0)
            {
                // A loop can read the same password in every round. It stays newer than the values of earlier rounds.
                _order.RemoveAt(place);
                _order.Add(id);
                return;
            }

            var entries = _groups.SelectMany(static group => group.Entries.Select(entry => (group.Length, Entry: entry))).ToList();
            if (_order.Count == MaxValues)
            {
                // A long loop reads new values all the time. The last ones are the most likely to appear again.
                var oldest = _order[0];
                _order.RemoveAt(0);
                entries.RemoveAll(item => item.Entry.Value.AsSpan().SequenceEqual(oldest));
                Overflowed = true;
            }
            _order.Add(id);
            foreach (var spelling in Spellings(text)) entries.Add((spelling.Length, new(Hint(spelling), Hash(spelling), id)));
            _groups = [.. entries.GroupBy(static item => item.Length)
                .Select(group => new Group(group.Key, Power(group.Key), [.. group.Select(static item => item.Entry)]))];
            Interlocked.Increment(ref _generation);
        }
    }

    // A workflow often joins a value into an address or into JSON text.
    private static HashSet<string> Spellings(string text)
    {
        var spellings = new HashSet<string>(StringComparer.Ordinal) { text };
        try
        {
            spellings.Add(Uri.EscapeDataString(text));
            spellings.Add(WebUtility.UrlEncode(text));
            spellings.Add(System.Web.HttpUtility.UrlEncode(text)); // Lowercase digits.
            spellings.Add(JavaScriptEncoder.Default.Encode(text));
            spellings.Add(JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { } // Half of a surrogate pair.
        return spellings;
    }

    /// <summary>
    /// A text of Super itself with a marker in place of each known value. A text that is too long or that cannot be
    /// checked within a second is withheld.
    /// </summary>
    internal string Mask(string text) => IsEmpty ? text : MaskKnown(text);

    // Its closure allocates, so a run without secrets stays out of it.
    private string MaskKnown(string text)
    {
        long start = Stopwatch.GetTimestamp();
        if (text.Length > MaxTextLength || Find(text, () => Stopwatch.GetTimestamp() - start >= Stopwatch.Frequency) is not { } matches)
            return ValueRedaction.RedactedValue;
        if (matches.Count == 0) return text;
        Report();
        return Super.Shared.RedactedText.Replace(text, matches, static _ => Marker);
    }

    /// <summary>
    /// The places that repeat a known value, in order and without overlaps. JSON can spell any character as an escape, also
    /// inside a text that holds JSON itself, so each level of escapes is read and searched too. Null if the time ended
    /// before all of the text was checked.
    /// </summary>
    internal IReadOnlyList<RedactionMatch>? Find(string text, Func<bool> expired)
    {
        var groups = _groups;
        var found = new List<RedactionMatch>();
        int[]? places = null;
        while (true)
        {
            foreach (var group in groups)
                if (group.Length <= text.Length && !Search(text, places, group, expired, found)) return null;
            if (!Unescape(ref text, ref places)) return Merge(found);
            if (expired()) return null;
        }
    }

    // Read one level of escapes. A place is where a character of the text begins in the original one. Returns false if the
    // text has no escape.
    private static bool Unescape(ref string text, ref int[]? places)
    {
        if (!text.Contains('\\')) return false;
        var plain = new StringBuilder(text.Length);
        var from = new int[text.Length + 1];
        for (int i = 0; i < text.Length; i++)
        {
            from[plain.Length] = places?[i] ?? i;
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                // Another character after a backslash is no escape. A path of Windows keeps its own backslashes.
                int simple = "\"\\/'bfnrt".IndexOf(text[i + 1]);
                if (simple >= 0) (c, i) = ("\"\\/'\b\f\n\r\t"[simple], i + 1);
                else if (text[i + 1] == 'u' && i + 5 < text.Length &&
                    ushort.TryParse(text.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
                    (c, i) = ((char)code, i + 5);
            }
            plain.Append(c);
        }
        if (plain.Length == text.Length) return false;
        from[plain.Length] = places?[text.Length] ?? text.Length;
        (text, places) = (plain.ToString(), from);
        return true;
    }

    /// <summary>
    /// Sort matches and join those that overlap. A detector never overlaps itself, so a joined match has a known value in it.
    /// </summary>
    internal static List<RedactionMatch> Merge(IEnumerable<RedactionMatch> found)
    {
        var matches = new List<RedactionMatch>();
        foreach (var next in found.OrderBy(static match => match.Index))
        {
            if (matches.Count > 0 && matches[^1] is var last && next.Index < last.Index + last.Length)
                matches[^1] = new(Detector, last.Index, Math.Max(last.Length, next.Index + next.Length - last.Index));
            else matches.Add(next);
        }
        return matches;
    }

    // Returns false if the time ended.
    private bool Search(string text, int[]? places, Group group, Func<bool> expired, List<RedactionMatch> found)
    {
        ulong rolling = 0;
        // The current match. Values of one length can overlap each other or themselves.
        int from = -1, to = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (i % 1024 == 0 && expired()) return false;
            rolling = rolling * _base + text[i];
            if (i >= group.Length) rolling -= text[i - group.Length] * group.Leaving;
            int start = i - group.Length + 1;
            if (start < 0) continue;
            uint hint = (uint)(rolling >> 44);
            foreach (var entry in group.Entries)
            {
                if (entry.Hint != hint) continue;
                if (expired()) return false;
                if (!Matches(entry, text.AsSpan(start, group.Length))) continue;
                if (start >= to)
                {
                    if (to > 0) found.Add(Match());
                    from = start;
                }
                to = i + 1;
                break;
            }
        }
        if (to > 0) found.Add(Match());
        return true;

        RedactionMatch Match() => places == null ? new(Detector, from, to - from) : new(Detector, places[from], places[to] - places[from]);
    }

    private uint Hint(string text)
    {
        ulong rolling = 0;
        foreach (char c in text) rolling = rolling * _base + c;
        return (uint)(rolling >> 44);
    }

    private ulong Power(int exponent)
    {
        ulong power = 1;
        for (int i = 0; i < exponent; i++) power *= _base;
        return power;
    }

    private bool Matches(Entry entry, ReadOnlySpan<char> text)
    {
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(_key, MemoryMarshal.AsBytes(text), hash);
        return CryptographicOperations.FixedTimeEquals(hash, entry.Hash);
    }

    private byte[] Hash(string text) => HMACSHA256.HashData(_key!, MemoryMarshal.AsBytes(text.AsSpan()));

    /// <summary>Note that a value was masked at the current <see cref="Place"/>. Each place counts once.</summary>
    internal void Report()
    {
        string place = Place is var (activity, name)
            ? $"argument {name} of activity {activity.Id} ({SecurityActivityMap.TypeName(activity.GetType())})" : "a text";
        lock (_gate)
            if (_seen.Count < MaxPlaces && _seen.Add(place)) _pending.Enqueue(place);
    }

    /// <summary>The next place that no warning has named yet.</summary>
    internal string? TakeReport()
    {
        if (IsEmpty) return null;
        lock (_gate) return _pending.TryDequeue(out var place) ? place : null;
    }
}
#pragma warning restore SUPEREXP001

using System.Activities;
using System.Buffers;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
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
    private const int MaxPlaces = 16, MaxLevels = 16;
    /// <summary>A longer text is withheld without a search.</summary>
    internal const int MaxTextLength = 1_000_000;

    /// <summary>The argument that the current thread filters, for the warning.</summary>
    [ThreadStatic] internal static (Activity Activity, string Name)? Place;

    // A search reads one of these arrays without a lock. A new value replaces the array.
    private volatile Group[] _groups = [];
    private readonly object _gate = new();
    // The entries of each value, the newest value last.
    private readonly List<(int Length, Entry Entry)[]> _values = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _pending = new();
    private byte[]? _key;
    private ulong _base;

    /// <summary>All values of one length. <paramref name="Leaving"/> removes the character that leaves the window.</summary>
    private sealed record Group(int Length, ulong Leaving, Entry[] Entries);
    /// <summary>
    /// One value. Hint is only 20 bits of a rolling hash. It selects the places that are worth an HMAC and is too short to
    /// calculate the value from it.
    /// </summary>
    private sealed record Entry(uint Hint, byte[] Hash);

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
        if (text is not { Length: >= MinLength }) return;
        // The search cannot know which escapes belong to the value itself. It reads all of them, also the one that a backslash
        // before the value makes of its first letter, as in a path of Windows. So what is left of the value then counts too.
        string[] forms = [.. new[] { text, ReadAll(text), ReadAll('\\' + text) }.Select(static form => form.Replace('+', ' ')).Distinct() // See Find.
            .Where(form => form.Length >= MinLength && form.Length <= text.Length && !string.IsNullOrWhiteSpace(form))];
        if (forms.Length == 0) return;

        lock (_gate)
        {
            if (_key == null)
            {
                Span<byte> number = stackalloc byte[sizeof(ulong)];
                RandomNumberGenerator.Fill(number);
                _base = MemoryMarshal.Read<ulong>(number) | 1;
                _key = RandomNumberGenerator.GetBytes(32);
            }
            (int Length, Entry Entry)[] entries = [.. forms.Select(form => (form.Length, new Entry(Hint(form), Hash(form))))];
            int place = _values.FindIndex(known => known[0].Entry.Hash.AsSpan().SequenceEqual(entries[0].Entry.Hash));
            if (place >= 0)
            {
                // A loop can read the same password in every round. It stays newer than the values of earlier rounds.
                _values.RemoveAt(place);
                _values.Add(entries);
                return;
            }

            if (_values.Count == MaxValues)
            {
                // A long loop reads new values all the time. The last ones are the most likely to appear again.
                _values.RemoveAt(0);
                Overflowed = true;
            }
            _values.Add(entries);
            _groups = [.. _values.SelectMany(static known => known).GroupBy(static item => item.Length)
                .Select(group => new Group(group.Key, Power(group.Key), [.. group.Select(static item => item.Entry)]))];
            Interlocked.Increment(ref _generation);
        }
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
    /// The places that repeat a known value, in order and without overlaps. JSON and addresses can spell any character as an
    /// escape, and one can hold the other, so each level of escapes is read and searched too. Null if the time ended before
    /// all of the text was checked.
    /// </summary>
    internal IReadOnlyList<RedactionMatch>? Find(string text, Func<bool> expired)
    {
        var groups = _groups;
        var found = new List<RedactionMatch>();
        int[]? places = null;
        while (true)
        {
            // An address can have a plus sign for a space, so both count as the same character.
            string plain = text.Replace('+', ' ');
            foreach (var group in groups)
                if (group.Length <= plain.Length && !Search(plain, places, group, expired, found)) return null;
            if (!Unescape(ref text, ref places)) return Merge(found);
            if (expired()) return null;
        }
    }

    // The text without any level of escapes.
    private static string ReadAll(string text)
    {
        int[]? places = null;
        for (int level = 0; level < MaxLevels && Unescape(ref text, ref places); level++) { }
        return text;
    }

    // Read one level of escapes. A place is where a character of the text begins in the original one. Returns false if the
    // text has no escape.
    private static bool Unescape(ref string text, ref int[]? places) =>
        Unescape('\\', ref text, ref places) || Unescape('%', ref text, ref places);

    private static bool Unescape(char first, ref string text, ref int[]? places)
    {
        if (!text.Contains(first)) return false;
        var plain = new StringBuilder(text.Length);
        var from = new int[text.Length + 1];
        Span<char> read = stackalloc char[2];
        for (int i = 0; i < text.Length;)
        {
            var (length, count) = text[i] != first ? default : first == '%' ? ReadAddress(text.AsSpan(i), read) : ReadJson(text.AsSpan(i), read);
            if (count == 0) (read[0], length, count) = (text[i], 1, 1);
            foreach (char c in read[..count])
            {
                from[plain.Length] = places?[i] ?? i;
                plain.Append(c);
            }
            i += length;
        }
        if (plain.Length == text.Length) return false;
        from[plain.Length] = places?[text.Length] ?? text.Length;
        (text, places) = (plain.ToString(), from);
        return true;
    }

    // Another character after a backslash is no escape. A path of Windows keeps its own backslashes.
    private static (int Length, int Count) ReadJson(ReadOnlySpan<char> text, Span<char> read)
    {
        int simple = text.Length < 2 ? -1 : "\"\\/'bfnrt".IndexOf(text[1]);
        if (simple >= 0) read[0] = "\"\\/'\b\f\n\r\t"[simple];
        else if (text.Length >= 6 && text[1] == 'u' &&
            ushort.TryParse(text.Slice(2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code)) read[0] = (char)code;
        else return default;
        return (simple >= 0 ? 2 : 6, 1);
    }

    // An address spells the bytes of a character in UTF-8. Programs differ in what they escape and in the case of the digits.
    private static (int Length, int Count) ReadAddress(ReadOnlySpan<char> text, Span<char> read)
    {
        Span<byte> bytes = stackalloc byte[4];
        int count = 0;
        while (count < 4 && text.Length >= 3 * count + 3 && text[3 * count] == '%' &&
            byte.TryParse(text.Slice(3 * count + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[count])) count++;
        return Rune.DecodeFromUtf8(bytes[..count], out var rune, out int used) == OperationStatus.Done ? (3 * used, rune.EncodeToUtf16(read)) : default;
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

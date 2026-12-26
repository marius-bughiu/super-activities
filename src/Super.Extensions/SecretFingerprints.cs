using System.Activities;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text.Encodings.Web;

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

    /// <summary>The argument that the current thread filters, for the warning.</summary>
    [ThreadStatic] internal static (Activity Activity, string Name)? Place;

    // A search reads one of these arrays without a lock. A new value replaces the array.
    private volatile Group[] _groups = [];
    private readonly object _gate = new();
    private readonly Queue<byte[]> _order = new();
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
            if (_order.Any(known => known.AsSpan().SequenceEqual(id))) return;

            var entries = _groups.SelectMany(static group => group.Entries.Select(entry => (group.Length, Entry: entry))).ToList();
            if (_order.Count == MaxValues)
            {
                // A long loop reads new values all the time. The last ones are the most likely to appear again.
                var oldest = _order.Dequeue();
                entries.RemoveAll(item => item.Entry.Value.AsSpan().SequenceEqual(oldest));
                Overflowed = true;
            }
            _order.Enqueue(id);
            foreach (var spelling in Spellings(text)) entries.Add((spelling.Length, new(Hint(spelling), Hash(spelling), id)));
            _groups = [.. entries.GroupBy(static item => item.Length)
                .Select(group => new Group(group.Key, Power(group.Key), [.. group.Select(static item => item.Entry)]))];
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

    internal bool Contains(string text) => Find(text, static () => false) is not { Count: 0 };

    /// <summary>The text with a marker in place of each known value.</summary>
    internal string Mask(string text)
    {
        if (Find(text, static () => false) is not { Count: > 0 } matches) return text;
        Report();
        return Replace(text, matches);
    }

    internal static string Replace(string text, IReadOnlyList<RedactionMatch> matches) =>
        Super.Shared.RedactedText.Replace(text, matches, static _ => Marker);

    /// <summary>
    /// The places that repeat a known value, in order and without overlaps. Null if the time ended before all of the text
    /// was checked.
    /// </summary>
    internal IReadOnlyList<RedactionMatch>? Find(string text, Func<bool> expired)
    {
        var groups = _groups;
        List<(int Start, int End)>? found = null;
        foreach (var group in groups)
        {
            if (group.Length > text.Length) continue;
            if (expired()) return null;
            Search(text, group, ref found);
        }
        if (found == null) return Array.Empty<RedactionMatch>();

        found.Sort();
        var matches = new List<RedactionMatch>(found.Count);
        var (start, end) = found[0];
        foreach (var (nextStart, nextEnd) in found)
        {
            if (nextStart >= end)
            {
                matches.Add(new(Detector, start, end - start));
                (start, end) = (nextStart, nextEnd);
            }
            else end = Math.Max(end, nextEnd);
        }
        matches.Add(new(Detector, start, end - start));
        return matches;
    }

    private void Search(string text, Group group, ref List<(int, int)>? found)
    {
        ulong rolling = 0;
        int next = group.Length - 1;
        for (int i = 0; i < text.Length; i++)
        {
            rolling = rolling * _base + text[i];
            if (i >= group.Length) rolling -= text[i - group.Length] * group.Leaving;
            if (i < next) continue;
            uint hint = (uint)(rolling >> 44);
            foreach (var entry in group.Entries)
            {
                if (entry.Hint != hint) continue;
                int start = i - group.Length + 1;
                if (!Matches(entry, text.AsSpan(start, group.Length))) continue;
                (found ??= []).Add((start, i + 1));
                next = i + group.Length;
                break;
            }
        }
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

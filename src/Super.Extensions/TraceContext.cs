using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Super.Extensions;

/// <summary>
/// A position in a distributed trace, in the format of W3C Trace Context level 2. Use it to continue
/// a caller's trace or to pass the current one to an HTTP request, a message or another process.
/// </summary>
internal sealed class TraceContext
{
    /// <summary>Name of the header or message key that holds the trace ID, the span ID and the flags.</summary>
    internal const string TraceParentKey = "traceparent";
    /// <summary>Name of the header or message key for the additional data of tracing systems.</summary>
    internal const string TraceStateKey = "tracestate";
    // The OpenTelemetry environment carrier uses the same names in uppercase.
    internal const string TraceParentVariable = "TRACEPARENT", TraceStateVariable = "TRACESTATE";

    internal const byte SampledFlag = 1, RandomFlag = 2;
    internal const int MaxStateLength = 512, MaxStateMembers = 32;
    private const int LongMember = 128, MaxKey = 256, MaxValue = 256, ParentLength = 55;

    internal TraceContext(string traceId, string spanId, byte flags, string? traceState = null)
    {
        TraceId = traceId;
        SpanId = spanId;
        Flags = flags;
        TraceState = traceState;
    }

    /// <summary>32 lowercase hexadecimal digits, not all zero.</summary>
    internal string TraceId { get; }
    /// <summary>16 lowercase hexadecimal digits of the span that other spans can name as their parent.</summary>
    internal string SpanId { get; }
    /// <summary>Whether the sender may have recorded this trace.</summary>
    internal bool IsSampled => (Flags & SampledFlag) != 0;
    /// <summary>Data of other tracing systems to pass on unchanged, or null.</summary>
    internal string? TraceState { get; }
    internal byte Flags { get; }

    /// <summary>The value to send under <see cref="TraceParentKey"/>.</summary>
    internal string TraceParent => string.Create(CultureInfo.InvariantCulture, $"00-{TraceId}-{SpanId}-{Flags:x2}");

    /// <inheritdoc/>
    public override string ToString() => TraceParent;

    /// <summary>
    /// Read a received context. False if <paramref name="traceParent"/> is absent or malformed. A malformed
    /// <paramref name="traceState"/> alone is dropped and reported in <paramref name="stateRejected"/>.
    /// </summary>
    internal static bool TryParse(string? traceParent, string? traceState, [NotNullWhen(true)] out TraceContext? context,
        out bool stateRejected)
    {
        context = null;
        stateRejected = false;
        var text = traceParent.AsSpan().Trim();
        if (text.Length < ParentLength || text[2] != '-' || text[35] != '-' || text[52] != '-' ||
            !IsHex(text[..2]) || !IsHex(text[53..55]) || !IsId(text[3..35]) || !IsId(text[36..52])) return false;
        bool current = text[..2].SequenceEqual("00");
        // A later version can append fields. Its other flags have no known meaning here.
        if (text[..2].SequenceEqual("ff") || text.Length > ParentLength && (current || text[ParentLength] != '-')) return false;
        int flags = byte.Parse(text[53..55], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) &
            (current ? SampledFlag | RandomFlag : SampledFlag);

        stateRejected = !TryNormalize(traceState, out var state);
        context = new(text[3..35].ToString(), text[36..52].ToString(), (byte)flags, state);
        return true;
    }

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }

    private static bool IsId(ReadOnlySpan<char> text) => IsHex(text) && !text.Trim('0').IsEmpty;

    // Whole members are removed when the list is too long, the largest ones first and then from the end.
    private static bool TryNormalize(string? text, out string? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var members = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in text.Split(','))
        {
            var member = part.Trim(' ', '\t');
            if (member.Length == 0) continue;
            int equals = member.IndexOf('=');
            if (equals < 0 || !IsKey(member.AsSpan(0, equals)) || !IsValue(member.AsSpan(equals + 1))) return false;
            // The most recent entry is on the left.
            if (!keys.Add(member[..equals])) continue;
            if (members.Count == MaxStateMembers) return false;
            members.Add(member);
        }

        int length = members.Sum(static member => member.Length + 1) - 1;
        for (int i = members.Count - 1; i >= 0 && length > MaxStateLength; i--)
            if (members[i].Length > LongMember) Remove(i);
        while (length > MaxStateLength) Remove(members.Count - 1);
        if (members.Count > 0) result = string.Join(',', members);
        return true;

        void Remove(int index)
        {
            length -= members[index].Length + 1;
            members.RemoveAt(index);
        }
    }

    private static bool IsKey(ReadOnlySpan<char> key)
    {
        if (key.Length is 0 or > MaxKey || key[0] is '_' or '-' or '*' or '/' or '@') return false;
        foreach (char c in key)
            if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '*' or '/' or '@')) return false;
        return true;
    }

    // The caller has already removed spaces at the end and split at commas.
    private static bool IsValue(ReadOnlySpan<char> value)
    {
        if (value.Length is 0 or > MaxValue) return false;
        foreach (char c in value)
            if (c is < ' ' or > '~' or '=') return false;
        return true;
    }
}

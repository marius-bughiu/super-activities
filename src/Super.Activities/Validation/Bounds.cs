namespace Super.Activities;

/// <summary>A range such as 1..10, 1.. or ..10, or one exact value. Both ends belong to it. The text names it in a message.</summary>
internal sealed record Bounds<T>(T? Low, T? High, string Text) where T : struct, IComparable<T>
{
    // The two ends can read the same text differently. A date alone starts at midnight and ends a day later.
    internal static Bounds<T>? Parse(string text, Func<string, T?> readLow, Func<string, T?> readHigh)
    {
        var dots = text.IndexOf("..", StringComparison.Ordinal);
        var (start, end) = dots < 0 ? (text, text) : (text[..dots].Trim(), text[(dots + 2)..].Trim());
        var (low, high) = (readLow(start), readHigh(end));
        var readable = (low != null || start.Length == 0) && (high != null || end.Length == 0) && (low ?? high) != null;
        if (!readable || low is { } first && high is { } last && first.CompareTo(last) > 0) return null;
        return new(low, high, dots < 0 ? text : high == null ? $"at least {start}" : low == null ? $"at most {end}" : $"from {start} to {end}");
    }

    internal bool Contains(T value) => !(Low?.CompareTo(value) > 0) && !(High?.CompareTo(value) < 0);
}

using System.Globalization;

namespace Super.Extensions;

/// <summary>One filtered request of a running activity. It waits for the record that places the activity in the tree.</summary>
internal sealed record SpanRequest(string? Name, SpanKind Kind, IReadOnlyList<KeyValuePair<string, object>> Attributes,
    SpanEvent? Event = null, string? ErrorType = null, bool OnRoot = false)
{
    /// <summary>The exception of the event. Its record can show later that a private step raised it.</summary>
    internal FaultIdentity? Origin { get; init; }
}

/// <summary>
/// A named moment within a span. Text is filtered.
/// </summary>
/// <param name="Name">Name of the event, or <c>exception</c>.</param>
/// <param name="Time">UTC time at which the workflow asked for it.</param>
/// <param name="Attributes">Text, Boolean, integer and floating-point values.</param>
/// <param name="Exception">The exception that the workflow recorded, if any. Its message follows the opt-in of the destination.</param>
internal sealed record SpanEvent(string Name, DateTime Time, IReadOnlyList<KeyValuePair<string, object>> Attributes,
    SpanFault? Exception = null);

/// <summary>What the workflow added to one span, within fixed limits.</summary>
internal sealed class SpanDetails
{
    // The default counts of the OpenTelemetry SDKs. They have no limit for text, but a request to a collector has.
    internal const int MaxAttributes = 128, MaxEvents = 128, MaxCharacters = 200_000;

    private readonly List<KeyValuePair<string, object>> _attributes = new();
    private readonly List<SpanEvent> _events = new();

    internal string? Name { get; private set; }
    internal SpanKind Kind { get; private set; }
    internal string? ErrorType { get; private set; }
    internal int Characters { get; private set; }
    internal IReadOnlyList<KeyValuePair<string, object>> Attributes => _attributes;
    internal IReadOnlyList<SpanEvent> Events => _events;

    /// <summary>False if a limit kept a part of the request out.</summary>
    internal bool Add(SpanRequest request)
    {
        if (request.Name != null) Name = request.Name;
        if (request.Kind != SpanKind.Internal) Kind = request.Kind;
        if (request.ErrorType != null) ErrorType = request.ErrorType;
        bool complete = true;
        foreach (var pair in request.Attributes) complete &= Set(pair);
        if (request.Event is not { } item) return complete;
        int size = item.Name.Length + (item.Exception?.Message?.Length ?? 0) + item.Attributes.Sum(Size);
        if (_events.Count == MaxEvents || Characters + size > MaxCharacters) return false;
        Characters += size;
        _events.Add(item);
        return complete;
    }

    // The last value of a name wins, as in the OpenTelemetry API.
    private bool Set(KeyValuePair<string, object> pair)
    {
        int index = _attributes.FindIndex(existing => existing.Key == pair.Key);
        int size = Size(pair) - (index < 0 ? 0 : Size(_attributes[index]));
        if (index < 0 && _attributes.Count == MaxAttributes || Characters + size > MaxCharacters) return false;
        Characters += size;
        if (index < 0) _attributes.Add(pair);
        else _attributes[index] = pair;
        return true;
    }

    private static int Size(KeyValuePair<string, object> pair) => pair.Key.Length + ((pair.Value as string)?.Length ?? 8);
}

/// <summary>Names and values that a workflow may add to telemetry.</summary>
internal static class CustomAttributes
{
    // Super, the platform and the OpenTelemetry conventions give these names a meaning that a workflow cannot change.
    private static readonly string[] ReservedPrefixes = [TelemetrySchema.Prefix, "uipath.", "otel.", "exception."];

    /// <summary>Explain why a workflow cannot use this name. Null if it can.</summary>
    internal static string? Validate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "An attribute needs a name.";
        if (name.Equals(TelemetryConventions.ErrorType, StringComparison.OrdinalIgnoreCase))
            return $"The attribute name '{name}' is reserved. Use Record Exception with Set error status instead.";
        foreach (var prefix in ReservedPrefixes)
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return $"The attribute name '{name}' is reserved. Names cannot start with '{prefix}'.";
        return null;
    }

    /// <summary>
    /// Filter the values like the properties of Track Event. A number or a Boolean keeps its type unless the
    /// policy changed its text. An empty value has no attribute.
    /// </summary>
    internal static KeyValuePair<string, object>[] Filter(IReadOnlyList<KeyValuePair<string, object?>> values,
        ValueRedaction redaction, Func<string, string> scrub)
    {
        var typed = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
            if (value != null && Validate(key) == null) typed[key] = value;
        return redaction.SerializeProperties(typed).Select(pair =>
        {
            var given = typed[pair.Key];
            var text = scrub(pair.Value);
            // Only numbers and Booleans become text again here. ToString of any other object can fail.
            return new KeyValuePair<string, object>(pair.Key,
                Typed(given) is { } value && text == Convert.ToString(given, CultureInfo.InvariantCulture) ? value : text);
        }).ToArray();
    }

    private static object? Typed(object? value) => value switch
    {
        bool => value,
        sbyte or byte or short or ushort or int or uint or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        ulong number when number <= long.MaxValue => (long)number,
        // The shortest text of a float, such as 0.1, differs from the one of the same number as a double.
        float number when float.IsFinite(number) => double.Parse(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
        double number when double.IsFinite(number) => value,
        // An amount fits into a double unless it has more than about 15 digits.
        decimal number when Math.Abs(number) < 1e27m && (decimal)(double)number == number => (double)number,
        _ => null,
    };
}

using System.Globalization;

namespace Super.Extensions;

/// <summary>One filtered request of a running activity. It waits for the record that places the activity in the tree.</summary>
internal sealed record SpanRequest(string? Name, SpanKind Kind, IReadOnlyList<KeyValuePair<string, object>> Attributes,
    SpanEvent? Event = null, string? ErrorType = null, bool OnRoot = false)
{
    /// <summary>The exception of the event. Its record can show later that a private step raised it.</summary>
    internal FaultIdentity? Origin { get; init; }
    /// <summary>How many credentials the filter knew.</summary>
    internal int Secrets { get; init; }
    /// <summary>
    /// Texts that a rule or the length limit changed, or that Super wrote for an object. They can have a part of
    /// a credential that nobody recognizes.
    /// </summary>
    internal IReadOnlyCollection<string> Changed { get; init; } = [];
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

    private List<KeyValuePair<string, object>> _attributes = new();
    private readonly List<SpanEvent> _events = new();
    private readonly HashSet<string> _changed = new(StringComparer.Ordinal);
    private int _secrets;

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
        _secrets = Math.Min(_secrets, request.Secrets);
        _changed.UnionWith(request.Changed);
        bool complete = true;
        foreach (var pair in request.Attributes) complete &= Set(pair);
        if (request.Event != null) complete &= Append(request.Event);
        // Keep none of a value that another one replaced or that a limit kept out.
        if (_changed.Count > 0) _changed.IntersectWith(Texts());
        return complete;
    }

    /// <summary>Texts of this span that can have a part of a credential that nobody recognizes.</summary>
    internal IReadOnlyCollection<string> Changed => _changed;
    internal bool HasChangedName => Name != null && _changed.Contains(Name);

    /// <summary>
    /// Check every text again if the run has learned a credential since. It can be found in a whole text only, so
    /// this withholds the others.
    /// </summary>
    internal void Protect(int secrets, Func<string, string> scrub)
    {
        if (secrets == _secrets) return;
        _secrets = secrets;
        if (Name != null) Name = Check(Name);
        _attributes = CheckAll(_attributes);
        for (int i = 0; i < _events.Count; i++)
            _events[i] = _events[i] with
            {
                Name = Check(_events[i].Name),
                Attributes = CheckAll(_events[i].Attributes),
                Exception = _events[i].Exception is { Message: { } message } fault ? fault with { Message = Check(message) } : _events[i].Exception
            };
        _changed.Clear();
        Characters = _attributes.Sum(Size) + _events.Sum(Size);

        string Check(string text) => _changed.Contains(text) ? ValueRedaction.RedactedValue : scrub(text);
        // As in the first filter, a name that repeats a credential takes its value with it.
        List<KeyValuePair<string, object>> CheckAll(IEnumerable<KeyValuePair<string, object>> pairs) =>
            pairs.Where(pair => scrub(pair.Key) == pair.Key).Select(CheckPair).ToList();
        KeyValuePair<string, object> CheckPair(KeyValuePair<string, object> pair)
        {
            string text = Convert.ToString(pair.Value, CultureInfo.InvariantCulture)!, safe = Check(text);
            return safe == text ? pair : new(pair.Key, safe);
        }
    }

    private IEnumerable<string> Texts()
    {
        if (Name != null) yield return Name;
        foreach (var pair in _attributes)
            if (pair.Value is string text) yield return text;
        foreach (var item in _events)
        {
            yield return item.Name;
            if (item.Exception?.Message is { } message) yield return message;
            foreach (var pair in item.Attributes)
                if (pair.Value is string text) yield return text;
        }
    }

    private bool Append(SpanEvent item)
    {
        int size = Size(item);
        if (_events.Count == MaxEvents || Characters + size > MaxCharacters) return false;
        Characters += size;
        _events.Add(item);
        return true;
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
    private static int Size(SpanEvent item) => item.Name.Length + (item.Exception?.Message?.Length ?? 0) + item.Attributes.Sum(Size);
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
    /// <param name="values">What the workflow gave.</param>
    /// <param name="redaction">The policy of the run.</param>
    /// <param name="changed">Receives the texts for <see cref="SpanRequest.Changed"/>.</param>
    internal static KeyValuePair<string, object>[] Filter(IReadOnlyList<KeyValuePair<string, object?>> values, ValueRedaction redaction,
        ICollection<string> changed)
    {
        var typed = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
            if (value != null && Validate(key) == null) typed[key] = value;
        return redaction.SerializeProperties(typed).Select(pair =>
        {
            var given = typed[pair.Key]!;
            // ToString of an object of other code can fail.
            var whole = given as string ?? (ValueRedaction.IsScalar(given) ? Convert.ToString(given, CultureInfo.InvariantCulture) : null);
            if (pair.Value == whole) return new KeyValuePair<string, object>(pair.Key, Typed(given) ?? whole);
            // A date only has another form.
            if (given is not (DateTime or DateTimeOffset)) changed.Add(pair.Value);
            return new KeyValuePair<string, object>(pair.Key, pair.Value);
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

namespace Super.Edi.Activities;

/// <summary>One element. It is a string, a string[] with components or a string[][] with repetitions, so that most elements need one object.</summary>
internal readonly struct Element
{
    private readonly object? _value;

    internal Element(string value) => _value = value;

    internal Element(IReadOnlyList<string[]> repetitions) =>
        _value = repetitions.Count > 1 ? repetitions.ToArray() : repetitions[0].Length > 1 ? repetitions[0] : repetitions[0][0];

    internal bool IsRepeated => _value is string[][];
    internal string? Simple => _value is null ? "" : _value as string;
    internal IReadOnlyList<string[]> Repetitions => _value switch
    {
        string[][] many => many,
        string[] one => [one],
        _ => [[Simple!]]
    };

    /// <summary>Returns a component, or an empty text if the element does not have it. Both numbers start at 1.</summary>
    internal string Get(int component = 1, int repetition = 1) => _value switch
    {
        string[][] many => repetition <= many.Length && component <= many[repetition - 1].Length ? many[repetition - 1][component - 1] : "",
        string[] one => repetition == 1 && component <= one.Length ? one[component - 1] : "",
        _ => repetition == 1 && component == 1 ? Simple! : ""
    };
}

/// <summary>A segment with its identifier and elements. Number is its position in the file, starting at 1.</summary>
internal sealed record Segment(int Number, string Id, IReadOnlyList<Element> Elements)
{
    internal Segment(string id, params string[] elements) : this(0, id, elements.Select(one => new Element(one)).ToArray()) { }

    /// <summary>Returns an element by its number from the standard, or an empty one.</summary>
    internal Element this[int number] => number <= Elements.Count ? Elements[number - 1] : new Element("");

    internal string Text(int number) => this[number].Get();

    internal Segment With(int number, Element value)
    {
        var elements = Elements.ToList();
        while (elements.Count < number) elements.Add(new Element(""));
        elements[number - 1] = value;
        return this with { Elements = elements };
    }

    internal Segment With(int number, string value) => With(number, new Element(value));

    /// <summary>Binary data can contain any delimiter.</summary>
    internal static bool IsBinary(string id, EdiFormat format) => format == EdiFormat.X12 ? id is "BIN" or "BDS" : id == "UNO";

    /// <summary>X12 uses two or three characters and EDIFACT three.</summary>
    internal static bool IsId(string text, EdiFormat format) => text.Length is 2 or 3 && (format == EdiFormat.X12 || text.Length == 3)
        && text[0] is >= 'A' and <= 'Z' && text.All(one => one is (>= 'A' and <= 'Z') or (>= '0' and <= '9'));
}

internal static class EdiError
{
    internal const string Binary = "Binary data is not supported.";

    /// <summary>Describes the place and never the content.</summary>
    internal static InvalidDataException At(int segment, string id, int element, string message) => new(Place(segment, id, element) + message);

    internal static string Place(int segment, string id, int element) =>
        $"Segment {segment}{(id.Length > 0 ? $" ({id})" : "")}{(element > 0 ? $", element {element}" : "")}: ";
}

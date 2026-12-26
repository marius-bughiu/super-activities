namespace Super.Edi.Activities;

internal enum EdiFormat { X12, Edifact }

/// <summary>Characters that an interchange uses between its parts, and the line breaks that make it readable.</summary>
internal sealed record Delimiters(char Element, char Component, char Segment)
{
    internal static readonly Delimiters X12 = new('*', ':', '~');
    internal static readonly Delimiters Edifact = new('+', ':', '\'') { Release = '?' };
    /// <summary>Control characters that syntax level B uses without a UNA.</summary>
    internal static readonly Delimiters EdifactControl = new('\x1D', '\x1F', '\x1C');

    /// <summary>Repetition separator of EDIFACT syntax version 4 without a UNA.</summary>
    internal const char StandardRepetition = '*';

    internal char? Repetition { get; init; }
    internal char? Release { get; init; }
    /// <summary>Decimal mark of the UNA. The activities return numbers as they are written.</summary>
    internal char Decimal { get; init; } = '.';
    internal bool HasUna { get; init; }
    internal string UnaLineBreak { get; init; } = "";
    internal string LineBreak { get; init; } = "";
    internal bool EndsWithLineBreak { get; init; }

    internal bool IsSpecial(char value) =>
        value == Element || value == Component || value == Segment || value == Repetition || value == Release;

    /// <summary>Without a UNA, a reader expects one of these two sets.</summary>
    internal bool IsStandardEdifact => Repetition is null or StandardRepetition
        && new[] { Edifact, EdifactControl }.Any(one => (Element, Component, Segment, Release) == (one.Element, one.Component, one.Segment, one.Release));

    internal static Delimiters Default(EdiFormat format) => format == EdiFormat.X12 ? X12 : Edifact;

    /// <summary>Two equal delimiters, or a letter as a delimiter, would give a wrong result without an error.</summary>
    internal Delimiters Check()
    {
        var used = new List<char> { Element, Component, Segment };
        if (Repetition is { } repetition) used.Add(repetition);
        if (Release is { } release) used.Add(release);
        return used.Distinct().Count() == used.Count && !used.Any(one => char.IsLetterOrDigit(one) || one == ' ' || char.IsSurrogate(one))
            ? this : throw new InvalidDataException("Segment 1: The delimiters are not different from each other, or one of them is a letter, a digit or a space.");
    }
}

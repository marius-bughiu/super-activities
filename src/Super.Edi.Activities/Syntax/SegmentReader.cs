using System.Text;

namespace Super.Edi.Activities;

/// <summary>
/// Reads one segment after the other. Every ISA and every UNA or UNB defines the delimiters again, because a file can
/// contain interchanges of several partners.
/// </summary>
internal sealed class SegmentReader
{
    private const string Start = "The input does not start with ISA, UNA or UNB.";
    private readonly CharSource _source;
    private readonly CancellationToken _cancellation;
    private readonly StringBuilder _text = new();
    private int _number, _length;
    private string _last = "";

    internal SegmentReader(CharSource source, CancellationToken cancellation = default, EdiFormat? expected = null)
    {
        (_source, _cancellation) = (source, cancellation);
        SkipBlank();
        Format = source.StartsWith("ISA") ? EdiFormat.X12 : source.StartsWith("UN") ? EdiFormat.Edifact : throw new InvalidDataException(Start);
        if (expected is { } format && format != Format)
            throw new InvalidDataException(Format == EdiFormat.X12 ? "The input is X12 and not EDIFACT." : "The input is EDIFACT and not X12.");
        Delimiters = Delimiters.Default(Format);
    }

    internal EdiFormat Format { get; }

    /// <summary>Delimiters of the segment that was read last.</summary>
    internal Delimiters Delimiters { get; private set; }

    /// <summary>Line break after the segment that was read last.</summary>
    internal string LineBreak { get; private set; } = "";

    /// <summary>Returns the next segment, or null at the end of the input.</summary>
    internal Segment? Read()
    {
        _cancellation.ThrowIfCancellationRequested();
        if (_last is "IEA" or "UNZ") SkipBlank();
        if (_source.Peek() < 0) return null;
        (_number, _length) = (checked(_number + 1), 0);
        var segment = Format == EdiFormat.X12 && _source.StartsWith("ISA") ? ReadIsa()
            : Format == EdiFormat.Edifact && (_source.StartsWith("UNA") || _source.StartsWith("UNB")) ? ReadUnb()
            : _number == 1 ? throw new InvalidDataException(Start)
            : ReadSegment(Delimiters);
        LineBreak = ReadLineBreak();
        if (segment.Id is "ISA" or "UNB") Delimiters = Delimiters with { LineBreak = LineBreak };
        _last = segment.Id;
        return segment;
    }

    /// <summary>Finds the delimiters by counting, so that a header with a wrong length still gives a clear error later.</summary>
    private Segment ReadIsa()
    {
        for (int at = 0; at < 3; at++) Next("ISA");
        char separator = Next("ISA");
        var elements = new List<Element>();
        while (elements.Count < 15)
        {
            char next = Next("ISA");
            if (next != separator) _text.Append(next);
            else elements.Add(new Element(Take()));
        }
        var (component, terminator) = (Next("ISA"), Next("ISA"));
        elements.Add(new Element(component.ToString()));
        // Older versions have a letter in this element.
        var repetition = elements[10].Simple is [var one] && !char.IsLetterOrDigit(one) && one != ' ' ? one : default(char?);
        Delimiters = new Delimiters(separator, component, terminator) { Repetition = repetition }.Check();
        return new Segment(_number, "ISA", elements);
    }

    private Segment ReadUnb()
    {
        char repetition = '*';
        if (_source.StartsWith("UNA"))
        {
            for (int at = 0; at < 3; at++) Next("UNA");
            var (component, element, mark, release) = (Next("UNA"), Next("UNA"), Next("UNA"), Next("UNA"));
            repetition = Next("UNA");
            Delimiters = new Delimiters(element, component, Next("UNA"))
            {
                Decimal = mark, Release = release == ' ' ? null : release, HasUna = true, UnaLineBreak = ReadLineBreak()
            }.Check();
        }
        else Delimiters = _source.Peek(3) == '\x1D' ? Delimiters.EdifactControl : Delimiters.Edifact;
        var segment = ReadSegment(Delimiters);
        if (segment.Id != "UNB")
            throw EdiError.At(_number, segment.Id, 0, segment.Id == "UIB" ? "Interactive EDIFACT is not supported." : "A UNB segment was expected.");
        // The repetition separator exists since syntax version 4. A space in the UNA means that it is not used.
        if (IsVersion4(segment) && repetition != ' ' && !Delimiters.IsSpecial(repetition))
            Delimiters = (Delimiters with { Repetition = repetition }).Check();
        return segment;
    }

    internal static bool IsVersion4(Segment unb) => unb[1].Get(2) is [>= '4' and <= '9', ..];

    private Segment ReadSegment(Delimiters delimiters)
    {
        string? id = null;
        var elements = new List<Element>();
        List<string> components = [];
        List<string[]> repetitions = [];
        while (true)
        {
            char next = Next(id ?? "");
            bool ends = next == delimiters.Segment;
            if (next == delimiters.Release) _text.Append(Next(id ?? ""));
            else if (id is null)
            {
                if (!ends && next != delimiters.Element)
                {
                    if (_text.Length == 3) throw NoId();
                    _text.Append(next);
                    continue;
                }
                id = Take();
                if (!Segment.IsId(id, Format)) throw NoId();
                if (id is "BIN" or "BDS" && Format == EdiFormat.X12 || id == "UNO" && Format == EdiFormat.Edifact)
                    throw EdiError.At(_number, id, 0, "Binary data is not supported.");
                if (ends) return new Segment(_number, id, []);
            }
            else if (next == delimiters.Component) components.Add(Take());
            else if (next == delimiters.Repetition) EndRepetition();
            else if (ends || next == delimiters.Element)
            {
                if (components.Count == 0 && repetitions.Count == 0) elements.Add(new Element(Take()));
                else
                {
                    EndRepetition();
                    elements.Add(new Element(repetitions));
                    repetitions.Clear();
                }
                if (ends) return new Segment(_number, id, elements.ToArray());
            }
            else _text.Append(next);
        }

        void EndRepetition()
        {
            components.Add(Take());
            repetitions.Add(components.ToArray());
            components.Clear();
        }
    }

    private InvalidDataException NoId() => EdiError.At(_number, "", 0,
        "The segment does not start with a segment identifier. Check the delimiters and the segment before it.");

    private string Take()
    {
        var text = _text.ToString();
        _text.Clear();
        return text;
    }

    private char Next(string id)
    {
        int next = _source.Read();
        if (next < 0) throw EdiError.At(_number, id, 0, "The input ends before the end of the segment.");
        if (++_length > Limits.SegmentCharacters)
            throw EdiError.At(_number, id, 0, $"The segment is longer than {Limits.SegmentCharacters} characters. Check the delimiters.");
        return (char)next;
    }

    /// <summary>Skips all line breaks before the next segment and returns the first one.</summary>
    private string ReadLineBreak()
    {
        var found = _source.Peek() switch { '\r' => _source.Peek(1) == '\n' ? "\r\n" : "\r", '\n' => "\n", _ => "" };
        while (_source.Peek() is '\r' or '\n') _source.Read();
        return found;
    }

    /// <summary>Some systems add spaces, a byte order mark or an end-of-file character around an interchange.</summary>
    private void SkipBlank()
    {
        while (_source.Peek() is ' ' or '\t' or '\r' or '\n' or '\x1A' or '\uFEFF') _source.Read();
    }
}

using System.Text;

namespace Super.Edi.Activities;

/// <summary>Writes segments. A value that the format cannot carry is an error with its position.</summary>
internal sealed class SegmentWriter
{
    private static readonly int[] IsaLengths = [2, 10, 2, 10, 2, 15, 2, 15, 6, 4, 1, 5, 9, 1, 1, 1];
    private readonly TextWriter _target;
    private readonly EdiFormat _format;
    private readonly Encoding? _encoding;
    private readonly StringBuilder _text = new();
    private Delimiters _delimiters;
    private int _number;
    private long _total;

    /// <summary>With an encoding, a character that it does not have is an error with its position.</summary>
    internal SegmentWriter(TextWriter target, EdiFormat format, Encoding? encoding = null) =>
        (_target, _format, _encoding, _delimiters) = (target, format, encoding, Delimiters.Default(format));

    /// <summary>Returns the element with a wrong length, or 0.</summary>
    internal static int WrongIsaElement(Segment isa)
    {
        for (int at = 0; at < IsaLengths.Length; at++)
            if (isa.Text(at + 1).Length != IsaLengths[at]) return at + 1;
        return 0;
    }

    /// <summary>Writes the header of an interchange and uses its delimiters from now on.</summary>
    internal void Start(Segment header, Delimiters delimiters)
    {
        // The reader finds the repetition separator with the same rules, so the writer must treat it as a delimiter.
        var repetition = _format == EdiFormat.X12 ? delimiters.Repetition ?? SegmentReader.IsaRepetition(header)
            : !SegmentReader.IsVersion4(header) ? null : delimiters.HasUna ? delimiters.Repetition : delimiters.Repetition ?? Delimiters.StandardRepetition;
        _delimiters = delimiters = (delimiters with { Repetition = repetition }).Check();
        if (_format == EdiFormat.X12)
        {
            Isa(header);
            return;
        }
        if (!delimiters.HasUna && !delimiters.IsStandardEdifact)
            throw EdiError.At(_number + 1, "UNB", 0, "The delimiters are not the standard ones, so the interchange needs a UNA.");
        if (delimiters.HasUna)
        {
            _text.Append("UNA").Append(delimiters.Component).Append(delimiters.Element).Append(delimiters.Decimal)
                .Append(delimiters.Release ?? ' ').Append(delimiters.Repetition ?? ' ').Append(delimiters.Segment).Append(delimiters.UnaLineBreak);
        }
        // UNB is read before the version is known, so its repetition separator is an ordinary character.
        _delimiters = delimiters with { Repetition = null };
        Write(header);
        _delimiters = delimiters;
    }

    internal void Write(Segment segment, bool last = false)
    {
        _number++;
        if (!Segment.IsId(segment.Id, _format)) throw EdiError.At(_number, "", 0, "The segment identifier is not valid.");
        if (Segment.IsBinary(segment.Id, _format)) throw EdiError.At(_number, segment.Id, 0, EdiError.Binary);
        _text.Append(segment.Id);
        for (int at = 0; at < segment.Elements.Count; at++)
        {
            _text.Append(_delimiters.Element);
            var element = segment.Elements[at];
            if (element.Simple is { } simple) Value(simple, segment.Id, at + 1);
            else Repetitions(element.Repetitions, segment.Id, at + 1);
        }
        End(segment.Id, last && !_delimiters.EndsWithLineBreak);
    }

    private void Repetitions(IReadOnlyList<string[]> repetitions, string id, int element)
    {
        for (int one = 0; one < repetitions.Count; one++)
        {
            if (one > 0) _text.Append(_delimiters.Repetition
                ?? throw EdiError.At(_number, id, element, "The element repeats, but the interchange has no repetition separator."));
            for (int component = 0; component < repetitions[one].Length; component++)
            {
                if (component > 0) _text.Append(_delimiters.Component);
                Value(repetitions[one][component], id, element);
            }
        }
    }

    private void Value(string value, string id, int element)
    {
        foreach (char one in value)
        {
            if (_delimiters.IsSpecial(one))
                _text.Append(_delimiters.Release ?? throw EdiError.At(_number, id, element,
                    "The value contains a delimiter. Remove the character or choose other delimiters."));
            _text.Append(one);
        }
    }

    private void Isa(Segment header)
    {
        _number++;
        if (header.Elements.Count != 16) throw EdiError.At(_number, "ISA", 0, "The segment needs 16 elements.");
        _text.Append("ISA");
        for (int at = 0; at < 16; at++)
        {
            var value = at == 15 ? _delimiters.Component.ToString()
                : at == 10 && _delimiters.Repetition is { } repetition ? repetition.ToString()
                : header.Elements[at].Simple ?? throw EdiError.At(_number, "ISA", at + 1, "The element cannot have components.");
            if (value.Length > IsaLengths[at]) throw EdiError.At(_number, "ISA", at + 1, $"The value is longer than {IsaLengths[at]} characters.");
            if (value.Contains(_delimiters.Element) || value.Contains(_delimiters.Segment))
                throw EdiError.At(_number, "ISA", at + 1, "The value contains a delimiter.");
            _text.Append(_delimiters.Element).Append(at == 12 ? value.PadLeft(9, '0') : value.PadRight(IsaLengths[at]));
        }
        End("ISA", false);
    }

    private void End(string id, bool withoutBreak)
    {
        // The reader counts the terminator too.
        if (_text.Length >= Limits.SegmentCharacters)
            throw EdiError.At(_number, id, 0, $"The segment is longer than {Limits.SegmentCharacters} characters.");
        _text.Append(_delimiters.Segment);
        if (!withoutBreak) _text.Append(_delimiters.LineBreak);
        var text = _text.ToString();
        _text.Clear();
        _total += text.Length;
        if (_target is StringWriter && _total > Limits.Characters)
            throw new InvalidDataException($"The result is larger than {Limits.Characters} characters. Write it in several parts or to files.");
        try { _encoding?.GetByteCount(text); }
        catch (EncoderFallbackException) { throw EdiError.At(_number, id, 0, "A value has a character that the encoding does not have."); }
        _target.Write(text);
    }
}

namespace Super.Edi.Activities;

/// <summary>Header and trailer of one level. Every trailer has a count and then the reference of its header.</summary>
internal sealed record Level(string Header, string Trailer, int Reference, string Name, string Content)
{
    internal const int Interchange = 0, Group = 1, Transaction = 2;

    private static readonly Level[] X12 =
        [new("ISA", "IEA", 13, "interchange", "groups"), new("GS", "GE", 6, "group", "transactions"), new("ST", "SE", 2, "transaction", "segments")];
    private static readonly Level[] Edifact =
        [new("UNB", "UNZ", 5, "interchange", "messages or groups"), new("UNG", "UNE", 5, "group", "messages"), new("UNH", "UNT", 1, "message", "segments")];

    internal static Level[] Of(EdiFormat format) => format == EdiFormat.X12 ? X12 : Edifact;

    /// <summary>Group control numbers of X12 are numbers, so 1 and 0001 are the same.</summary>
    internal bool SameReference(string one, string other) => one == other || one.Length > 0 && other.Length > 0 && Normal(one) == Normal(other);

    internal string Normal(string reference) => Header == "GS" && reference.All(IsDigit) ? reference.TrimStart('0') : reference;

    internal static bool IsDigit(char one) => one is >= '0' and <= '9';

    internal static bool SameCount(string text, int count) =>
        text.Length is > 0 and <= 18 && text.All(IsDigit) && long.Parse(text) == count;
}

internal enum EnvelopeError { None, NoTrailer, OtherReference, OtherCount, BadReference }

/// <summary>What is known at the end of an interchange, a group or a transaction.</summary>
internal sealed record Scope(Segment Header, string Reference, string FullReference, int Count, EnvelopeError Error);

/// <summary>Follows the envelopes of all segments. Derived classes build a document, split a file or write an acknowledgment.</summary>
internal abstract class EnvelopeHandler
{
    private sealed class Open
    {
        internal Segment Header = null!;
        internal string Reference = "", FullReference = "";
        /// <summary>Only a transaction can be rejected by its reference, so issues of the outer levels have none.</summary>
        internal string? TransactionReference;
        internal int Count;
        internal bool BadReference, Groups;
        internal HashSet<string> References = new(StringComparer.Ordinal);
    }

    private readonly Open?[] _open = new Open?[3];
    private readonly Level[] _levels;
    private Segment _last = null!;

    protected EnvelopeHandler(EdiFormat format, Issues issues) => (Format, Issues, _levels) = (format, issues, Level.Of(format));

    protected EdiFormat Format { get; }
    protected Issues Issues { get; }
    protected Delimiters Delimiters { get; private set; } = Delimiters.X12;

    /// <summary>Reference of the innermost open level, as Issues and Rejected use it.</summary>
    protected string FullReference => (_open[2] ?? _open[1] ?? _open[0])?.FullReference ?? "";

    protected abstract void OnOpen(int level, Segment header);
    protected abstract void OnBody(Segment segment, bool inTransaction);
    /// <summary>The trailer is missing if the file ends or the next header comes first.</summary>
    protected abstract void OnClose(int level, Segment? trailer, Scope scope);

    internal void Read(SegmentReader reader)
    {
        while (reader.Read() is { } segment)
        {
            Delimiters = reader.Delimiters with { EndsWithLineBreak = reader.LineBreak.Length > 0 };
            Add(segment);
        }
        End();
    }

    internal void End() => CloseFrom(0);

    internal void Add(Segment segment)
    {
        for (int level = 0; level < 3; level++)
            if (segment.Id == _levels[level].Header)
            {
                OpenLevel(level, segment);
                _last = segment;
                return;
            }
            else if (segment.Id == _levels[level].Trailer)
            {
                CloseFrom(level + 1);
                _last = segment;
                if (_open[level] is null) throw Structure(segment, $"The {_levels[level].Name} has no {_levels[level].Header} segment.");
                Close(level, segment);
                return;
            }
        _last = segment;
        if (_open[2] is { } transaction) transaction.Count++;
        else if (Format == EdiFormat.Edifact || _open[1] is not null || _open[0] is not { Count: 0 })
            throw Structure(segment, $"The segment is outside of a {_levels[2].Name}.");
        OnBody(segment, _open[2] is not null);
    }

    private void OpenLevel(int level, Segment header)
    {
        CloseFrom(level);
        var parent = level == 0 ? null : _open[1] ?? _open[0] ?? throw Structure(header, $"The segment is outside of an interchange.");
        if (level == 2 && Format == EdiFormat.X12 && _open[1] is null) throw Structure(header, "The transaction is outside of a group.");
        if (parent is not null)
        {
            // Trailers count either groups or messages, so a mixture has no correct count.
            if (level == 1 && !parent.Groups && parent.Count > 0 || level == 2 && _open[1] is null && parent.Groups)
                throw Structure(header, "The interchange has messages inside and outside of groups.");
            parent.Groups = level == 1;
            parent.Count++;
        }
        var rule = _levels[level];
        var reference = header.Text(rule.Reference);
        var open = _open[level] = new Open
        {
            Header = header, Reference = reference, Count = level == 2 ? 2 : 0,
            FullReference = level == 2 && _open[1] is { } group ? $"{group.Reference}/{reference}" : reference
        };
        if (level == 2) open.TransactionReference = open.FullReference;
        if (level == 0 && header.Id == "ISA" && SegmentWriter.WrongIsaElement(header) is > 0 and var wrong)
            Issues.Add(header.Number, header.Id, wrong, null, "The element does not have the fixed length.");
        if (reference.Length == 0 || parent?.References.Add(rule.Normal(reference)) == false)
        {
            open.BadReference = true;
            Issues.Add(header.Number, header.Id, rule.Reference, open.TransactionReference,
                reference.Length == 0 ? "The control number is empty." : $"The control number occurs twice in this {(_open[1] is not null && level == 2 ? "group" : "interchange")}.");
        }
        OnOpen(level, header);
    }

    private void CloseFrom(int level)
    {
        for (int one = 2; one >= level; one--)
            if (_open[one] is { } open)
            {
                Issues.Add(_last.Number, _last.Id, 0, open.TransactionReference, $"The {_levels[one].Trailer} segment of the {_levels[one].Name} is missing.");
                Finish(one, null, EnvelopeError.NoTrailer);
            }
    }

    private void Close(int level, Segment trailer)
    {
        var (rule, open) = (_levels[level], _open[level]!);
        var error = open.BadReference ? EnvelopeError.BadReference : EnvelopeError.None;
        if (!Level.SameCount(trailer.Text(1), open.Count))
        {
            error = EnvelopeError.OtherCount;
            Issues.Add(trailer.Number, trailer.Id, 1, open.TransactionReference, $"The count is wrong. The {rule.Name} has {open.Count} {rule.Content}.");
        }
        if (!rule.SameReference(open.Reference, trailer.Text(2)))
        {
            error = EnvelopeError.OtherReference;
            Issues.Add(trailer.Number, trailer.Id, 2, open.TransactionReference, $"The control number differs from the {rule.Header} segment {open.Header.Number}.");
        }
        Finish(level, trailer, error);
    }

    private void Finish(int level, Segment? trailer, EnvelopeError error)
    {
        var open = _open[level]!;
        _open[level] = null;
        OnClose(level, trailer, new Scope(open.Header, open.Reference, open.FullReference, open.Count, error));
    }

    private static InvalidDataException Structure(Segment segment, string message) => EdiError.At(segment.Number, segment.Id, 0, message);
}

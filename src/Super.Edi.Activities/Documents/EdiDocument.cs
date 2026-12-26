using System.Text;

namespace Super.Edi.Activities;

/// <summary>Interchanges in memory. It is the common form of the JSON text, the tables and the EDI text.</summary>
internal sealed record EdiDocument(EdiFormat Format, List<Interchange> Interchanges)
{
    /// <summary>Writes the document. Counts and references of the trailers always fit the content.</summary>
    internal string ToText(Encoding? encoding = null, CancellationToken cancellation = default)
    {
        using var text = new StringWriter(new StringBuilder());
        var writer = new SegmentWriter(text, Format, encoding);
        foreach (var interchange in Interchanges) Write(writer, Level.Of(Format), interchange, cancellation);
        return text.ToString();
    }

    private static void Write(SegmentWriter writer, Level[] levels, Interchange interchange, CancellationToken cancellation)
    {
        Require(interchange.Header, levels[0]);
        writer.Start(interchange.Header, interchange.Delimiters);
        foreach (var segment in interchange.Segments) Body(segment);
        bool grouped = interchange.Groups.Any(one => one.Header is not null);
        if (interchange.Groups.Any(one => one.Header is null) && (grouped || levels[0].Header == "ISA"))
            throw new InvalidDataException(grouped ? "The interchange has messages inside and outside of groups." : "A group has no header.");
        int messages = 0;
        foreach (var group in interchange.Groups)
        {
            if (group.Header is { } header)
            {
                Require(header, levels[1]);
                writer.Write(header);
            }
            foreach (var transaction in group.Transactions)
            {
                cancellation.ThrowIfCancellationRequested();
                Require(transaction.Header, levels[2]);
                writer.Write(transaction.Header);
                foreach (var segment in transaction.Segments) Body(segment);
                writer.Write(Trailer(levels[2], transaction.Header, transaction.Segments.Count + 2, transaction.Trailer));
            }
            if (group.Header is null) messages += group.Transactions.Count;
            else writer.Write(Trailer(levels[1], group.Header, group.Transactions.Count, group.Trailer));
        }
        writer.Write(Trailer(levels[0], interchange.Header, grouped ? interchange.Groups.Count : messages, interchange.Trailer), last: true);

        void Body(Segment segment)
        {
            if (levels.Any(level => segment.Id == level.Header || segment.Id == level.Trailer))
                throw new InvalidDataException($"A segment list contains {segment.Id}. Headers and trailers have their own properties.");
            writer.Write(segment);
        }
    }

    private static void Require(Segment header, Level level)
    {
        if (header.Id != level.Header) throw new InvalidDataException($"The header of the {level.Name} is not a {level.Header} segment.");
        if (header.Text(level.Reference).Length == 0)
            throw new InvalidDataException($"Element {level.Reference} of the {level.Header} segment is empty. It needs a control number.");
    }

    /// <summary>Keeps a correct trailer as it was written, for example a count with leading zeros.</summary>
    internal static Segment Trailer(Level level, Segment header, int count, Segment? given)
    {
        if (given is not null && given.Id != level.Trailer)
            throw new InvalidDataException($"The trailer of the {level.Name} is not a {level.Trailer} segment.");
        var trailer = given ?? new Segment(level.Trailer);
        // The writer pads the control number of an ISA to nine digits.
        var reference = header.Id == "ISA" ? header.Text(level.Reference).PadLeft(9, '0') : header.Text(level.Reference);
        if (!Level.SameCount(trailer.Text(1), count)) trailer = trailer.With(1, count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return level.SameReference(reference, trailer.Text(2)) ? trailer : trailer.With(2, reference);
    }
}

internal sealed class Interchange
{
    internal Delimiters Delimiters = Delimiters.X12;
    internal Segment Header = null!;
    /// <summary>X12 allows segments such as TA1 between the ISA and the first group.</summary>
    internal List<Segment> Segments = [];
    internal List<Group> Groups = [];
    internal Segment? Trailer;
}

/// <summary>A group. EDIFACT messages without a UNG are in one group without a header.</summary>
internal sealed class Group
{
    internal Segment? Header, Trailer;
    internal List<Transaction> Transactions = [];
}

internal sealed class Transaction
{
    internal Segment Header = null!;
    internal List<Segment> Segments = [];
    internal Segment? Trailer;
    internal string Reference = "";
    /// <summary>Values by the names of a map. The map replaces the segments in the JSON text.</summary>
    internal (EdiMap Map, MapItem Item)? Mapped;
}

/// <summary>Builds a document from segments.</summary>
internal sealed class DocumentBuilder : EnvelopeHandler
{
    private int _values;
    private Interchange _interchange = null!;
    private Transaction _transaction = null!;

    private DocumentBuilder(EdiFormat format, Issues issues) : base(format, issues) => Document = new EdiDocument(format, []);

    private EdiDocument Document { get; }

    internal static EdiDocument Read(SegmentReader reader, Issues issues)
    {
        var builder = new DocumentBuilder(reader.Format, issues);
        builder.Read(reader);
        return builder.Document;
    }

    /// <summary>Orders segments of a table into a document. The writer corrects the counts, so nobody reads these issues.</summary>
    internal static EdiDocument From(EdiFormat format, IEnumerable<(Segment Segment, Delimiters Delimiters)> segments)
    {
        var builder = new DocumentBuilder(format, new Issues());
        foreach (var (segment, delimiters) in segments)
        {
            builder.Add(segment);
            builder._interchange.Delimiters = delimiters;
        }
        builder.End();
        return builder.Document;
    }

    protected override void OnOpen(int level, Segment header)
    {
        Count(header);
        if (level == Level.Interchange) Document.Interchanges.Add(_interchange = new Interchange { Header = header, Delimiters = Delimiters });
        else if (level == Level.Group) _interchange.Groups.Add(new Group { Header = header });
        else
        {
            if (Format == EdiFormat.Edifact && _interchange.Groups.Count == 0) _interchange.Groups.Add(new Group());
            _interchange.Groups[^1].Transactions.Add(_transaction = new Transaction { Header = header, Reference = FullReference });
        }
    }

    protected override void OnBody(Segment segment, bool inTransaction)
    {
        Count(segment);
        (inTransaction ? _transaction.Segments : _interchange.Segments).Add(segment);
    }

    protected override void OnClose(int level, Segment? trailer, Scope scope)
    {
        if (level == Level.Transaction) _transaction.Trailer = trailer;
        else if (level == Level.Group) _interchange.Groups[^1].Trailer = trailer;
        else
        {
            _interchange.Trailer = trailer;
            // The delimiters of the next interchange are already known if this one has no trailer.
            _interchange.Delimiters = _interchange.Delimiters with { EndsWithLineBreak = trailer is null ? _interchange.Delimiters.LineBreak.Length > 0 : Delimiters.EndsWithLineBreak };
        }
    }

    private void Count(Segment segment)
    {
        foreach (var element in segment.Elements) _values += element.Simple is not null ? 1 : element.Repetitions.Sum(one => one.Length);
        if (++_values > Limits.Values)
            throw EdiError.At(segment.Number, segment.Id, 0, $"The input has more than {Limits.Values} values. Split it with Split EDI Interchange first.");
    }
}

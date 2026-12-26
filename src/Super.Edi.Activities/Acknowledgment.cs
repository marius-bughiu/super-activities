using System.Globalization;

namespace Super.Edi.Activities;

/// <summary>
/// Collects the result of every group and transaction and writes the answer. It contains only the few codes for the
/// problems that these activities find.
/// </summary>
internal sealed class Acknowledgment : EnvelopeHandler
{
    private sealed record Item(Segment Header, string Reference, string FullReference)
    {
        internal EnvelopeError Error;
        internal bool Rejected;
        internal bool Accepted => Error == EnvelopeError.None && !Rejected;
    }

    private sealed class Part
    {
        internal Segment? Header, Trailer;
        internal EnvelopeError Error;
        internal readonly List<Item> Items = [];
    }

    private sealed class Received
    {
        internal Segment Header = null!;
        internal Delimiters Delimiters = null!;
        internal EnvelopeError Error;
        internal readonly List<Part> Parts = [];
    }

    private readonly List<Received> _received = [];

    internal Acknowledgment(EdiFormat format, Issues issues) : base(format, issues) { }

    /// <summary>No problem was found and nobody rejected a transaction.</summary>
    internal bool IsAccepted => Issues.Count == 0 && !_received.Any(one => one.Parts.Any(part => part.Items.Any(item => item.Rejected)));

    protected override void OnOpen(int level, Segment header)
    {
        if (level == Level.Interchange) _received.Add(new Received { Header = header, Delimiters = Delimiters });
        else if (level == Level.Group) _received[^1].Parts.Add(new Part { Header = header });
        else
        {
            if (Format == EdiFormat.Edifact && _received[^1].Parts.Count == 0) _received[^1].Parts.Add(new Part());
            _received[^1].Parts[^1].Items.Add(new Item(header, header.Text(Level.Of(Format)[2].Reference), FullReference));
        }
    }

    protected override void OnBody(Segment segment, bool inTransaction) { }

    protected override void OnClose(int level, Segment? trailer, Scope scope)
    {
        if (level == Level.Interchange) _received[^1].Error = scope.Error;
        else if (level == Level.Group)
        {
            (_received[^1].Parts[^1].Error, _received[^1].Parts[^1].Trailer) = (scope.Error, trailer);
            // AK9 cannot accept a group without a transaction.
            if (Format == EdiFormat.X12 && scope.Count == 0) Issues.Add(scope.Header.Number, scope.Header.Id, 0, null, "The group has no transactions.");
        }
        else _received[^1].Parts[^1].Items[^1].Error = scope.Error;
    }

    /// <summary>Marks the transactions that a later check of the workflow refused. A reference names one, or all with the same number in one group.</summary>
    internal void Reject(IReadOnlyList<string> references)
    {
        if (references.Count == 0) return;
        var known = _received.SelectMany((one, at) => one.Parts.SelectMany(part => part.Items).Select(item => (Interchange: at, Item: item)))
            .SelectMany(one => new[] { one.Item.Reference, one.Item.FullReference }.Distinct().Select(name => (name, one))).ToLookup(one => one.name, one => one.one);
        for (int at = 0; at < references.Count; at++)
        {
            var found = known[references[at]?.Trim() ?? ""].ToArray();
            // Issues has the same reference for duplicates in one interchange, so it is not known which one is meant.
            int places = found.Select(one => (one.Interchange, one.Item.FullReference)).Distinct().Take(2).Count();
            if (places != 1)
                throw new ArgumentException($"Item {at + 1} of RejectedReferences names {(places == 0 ? "no transaction" : "several transactions. Use the form group/transaction, or split the input by interchange first")}.", "RejectedReferences");
            foreach (var (_, item) in found) item.Rejected = true;
        }
    }

    /// <summary>Writes a 997 or 999. Functional acknowledgments in the input get no answer, so that two partners never answer each other forever.</summary>
    internal EdiDocument ToX12(X12AcknowledgmentType type, string controlNumber, DateTime time, string? version)
    {
        bool is999 = type == X12AcknowledgmentType.Implementation999;
        var document = new EdiDocument(EdiFormat.X12, []);
        int groups = 0;
        foreach (var received in _received)
        {
            var parts = received.Parts.Where(one => one.Header!.Text(1) != "FA").ToArray();
            if (parts.Length == 0) continue;
            var isa = received.Header;
            // A group header has room for one sender, receiver and version.
            var answers = parts.ToLookup(one => (Receiver: one.Header!.Text(3), Sender: one.Header.Text(2), Version: version ?? one.Header.Text(8)));
            var answer = new Interchange
            {
                Delimiters = received.Delimiters,
                // The new ISA has no authorization and security values, because those of the partner can be secret.
                Header = new Segment("ISA", "00", "", "00", "", isa.Text(7), isa.Text(8), isa.Text(5), isa.Text(6), "", "", isa.Text(11), isa.Text(12), "", "0", isa.Text(15), isa.Text(16)),
                Groups = answers.Select(one => new Group { Header = new Segment("GS", "FA", one.Key.Receiver, one.Key.Sender, one.First().Header!.Text(4), "", "", "X", one.Key.Version) }).ToList()
            };
            // The interchange has the number of its first group.
            NewInterchange.Fill(answer, EdiFormat.X12, Next(controlNumber, groups), time);
            foreach (var (group, answered) in answer.Groups.Zip(answers))
            {
                group.Header = NewInterchange.FillGroup(group.Header!, Next(controlNumber, groups++), time);
                foreach (var part in answered)
                {
                    var number = (group.Transactions.Count + 1).ToString("D4", CultureInfo.InvariantCulture);
                    var header = is999 ? new Segment("ST", "999", number, answered.Key.Version) : new Segment("ST", "997", number);
                    group.Transactions.Add(new Transaction { Header = header, Segments = X12Segments(part, is999) });
                }
            }
            document.Interchanges.Add(answer);
        }
        return document;
    }

    private static List<Segment> X12Segments(Part part, bool is999)
    {
        var header = part.Header!;
        List<Segment> segments = [is999 ? new Segment("AK1", header.Text(1), header.Text(6), header.Text(8)) : new Segment("AK1", header.Text(1), header.Text(6))];
        int accepted = 0;
        // A wrong trailer rejects the whole group, so its transactions are not listed.
        if (part.Error == EnvelopeError.None)
            foreach (var item in part.Items)
            {
                var start = new Segment("AK2", item.Header.Text(1), item.Header.Text(2));
                segments.Add(is999 && item.Header.Text(3) is { Length: > 0 } implementation ? start.With(3, implementation) : start);
                var name = is999 ? "IK5" : "AK5";
                segments.Add(item.Accepted ? new Segment(name, "A") : new Segment(name, "R", item.Error switch
                {
                    EnvelopeError.NoTrailer => "2", EnvelopeError.OtherReference => "3", EnvelopeError.OtherCount => "4", EnvelopeError.BadReference => "7", _ => "5"
                }));
                if (item.Accepted) accepted++;
            }
        string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
        var included = part.Trailer?.Text(1) is { Length: > 0 and <= 6 } given && given.All(Level.IsDigit) ? given : Text(part.Items.Count);
        var end = new Segment("AK9", part.Error != EnvelopeError.None || accepted == 0 ? "R" : accepted == part.Items.Count ? "A" : "P",
            included, Text(part.Items.Count), Text(accepted));
        segments.Add(part.Error switch
        {
            EnvelopeError.None => end,
            EnvelopeError.NoTrailer => end.With(5, "3"),
            EnvelopeError.OtherReference => end.With(5, "4"),
            EnvelopeError.OtherCount => end.With(5, "5"),
            _ => end.With(5, "6")
        });
        return segments;
    }

    /// <summary>Writes a CONTRL. An interchange that contains only CONTRL messages gets no answer.</summary>
    internal EdiDocument ToContrl(string controlNumber, DateTime time, string? version)
    {
        var document = new EdiDocument(EdiFormat.Edifact, []);
        foreach (var received in _received)
        {
            var items = received.Parts.SelectMany(one => one.Items).ToArray();
            if (items.Length > 0 && items.All(IsContrl)) continue;
            var unb = received.Header;
            var header = new Segment(0, "UNB", [unb[1], unb[3], unb[2]]);
            // An answer to a test is a test too.
            if (unb.Text(11).Length > 0) header = header.With(11, unb[11]);
            var type = (version ?? (SegmentReader.IsVersion4(unb) ? "4:1:UN" : "D:3:UN")).Split(':');
            var message = new Transaction { Header = new Segment(0, "UNH", [new Element("1"), new Element([[.. type.Prepend("CONTRL")]])]) };
            message.Segments.Add(Answer("UCI", [unb[5], unb[2], unb[3]], received.Error, false, "UNB", "UNZ"));
            if (received.Error == EnvelopeError.None)
                foreach (var part in received.Parts)
                {
                    if (part.Header is { } group) message.Segments.Add(Answer("UCF", [group[5], group[2], group[3]], part.Error, false, "UNG", "UNE"));
                    if (part.Error != EnvelopeError.None) continue;
                    foreach (var item in part.Items.Where(one => !IsContrl(one)))
                        message.Segments.Add(Answer("UCM", [item.Header[1], item.Header[2]], item.Error, item.Rejected, "UNH", "UNT"));
                }
            var answer = new Interchange { Delimiters = received.Delimiters, Header = header, Groups = [new Group { Transactions = [message] }] };
            var number = document.Interchanges.Count == 0 ? controlNumber : Next(controlNumber, document.Interchanges.Count);
            NewInterchange.Fill(answer, EdiFormat.Edifact, number, time);
            document.Interchanges.Add(answer);
        }
        return document;

        static bool IsContrl(Item item) => item.Header.Text(2) == "CONTRL";
    }

    /// <summary>Action 7 acknowledges this level and 4 rejects it. The error code and the segment with the error follow.</summary>
    private static Segment Answer(string id, Element[] start, EnvelopeError error, bool rejected, string header, string trailer)
    {
        if (error == EnvelopeError.None && !rejected) return new Segment(0, id, [.. start, new Element("7")]);
        var (code, place) = error switch
        {
            EnvelopeError.NoTrailer => ("13", trailer),
            EnvelopeError.OtherReference => ("28", trailer),
            EnvelopeError.OtherCount => ("29", trailer),
            EnvelopeError.BadReference => (start[0].Get().Length == 0 ? "13" : "26", header),
            _ => ("18", "")
        };
        var segment = new Segment(0, id, [.. start, new Element("4"), new Element(code)]);
        return place.Length > 0 ? segment.With(segment.Elements.Count + 1, place) : segment;
    }

    /// <summary>Counts up if the input needs several answers.</summary>
    private string Next(string controlNumber, int step)
    {
        if (step == 0) return controlNumber;
        if (!long.TryParse(controlNumber, NumberStyles.None, CultureInfo.InvariantCulture, out long number))
            throw new ArgumentException("ControlNumber must be a number, because the input needs several answers and each gets its own number.", "ControlNumber");
        var next = (number + step).ToString(CultureInfo.InvariantCulture).PadLeft(controlNumber.Length, '0');
        return next.Length <= (Format == EdiFormat.X12 ? 9 : 14) ? next : throw new ArgumentException("ControlNumber is too large for the number of answers.", "ControlNumber");
    }
}

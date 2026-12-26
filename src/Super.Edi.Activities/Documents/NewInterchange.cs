using System.Globalization;

namespace Super.Edi.Activities;

/// <summary>
/// Creates an interchange from the header segments of a partner. This needs no list of sender, qualifier and version
/// inputs, and a partner can send the segments as a text.
/// </summary>
internal static class NewInterchange
{
    internal static EdiDocument Create(string header, EdiFormat format, string controlNumber, DateTime time, EdiMap map, List<MapItem> items)
    {
        if (items.Count == 0) throw new InvalidDataException("There is no transaction to write.");
        var interchange = Read(header, format);
        Fill(interchange, format, controlNumber, time);
        foreach (var item in items)
        {
            var number = (interchange.Groups[0].Transactions.Count + 1).ToString(CultureInfo.InvariantCulture);
            var start = format == EdiFormat.X12
                ? new Segment("ST", map.Implementation is { } version ? [map.Transaction, number.PadLeft(4, '0'), version] : [map.Transaction, number.PadLeft(4, '0')])
                : new Segment(0, "UNH", [new Element(number), new Element([map.Transaction.Split(':')])]);
            interchange.Groups[0].Transactions.Add(new Transaction { Header = start, Segments = MapWriter.Write(map, item) });
        }
        return new EdiDocument(format, [interchange]);
    }

    /// <summary>Checks a control number that the workflow supplies. The workflow keeps the last one, for example in an asset.</summary>
    internal static string CheckNumber(string? number, EdiFormat format)
    {
        number = number?.Trim() ?? "";
        if (format == EdiFormat.X12)
        {
            if (number.Length is 0 or > 9 || !number.All(Level.IsDigit) || number.All(one => one == '0'))
                throw new ArgumentException("ControlNumber must be a number from 1 to 999999999.", "ControlNumber");
            return number.TrimStart('0');
        }
        return number.Length is > 0 and <= 14 ? number : throw new ArgumentException("ControlNumber must have 1 to 14 characters.", "ControlNumber");
    }

    /// <summary>Sets the time and the control number of an interchange and of its group.</summary>
    internal static void Fill(Interchange interchange, EdiFormat format, string controlNumber, DateTime time)
    {
        var group = interchange.Groups[0];
        string Time(string pattern) => time.ToString(pattern, CultureInfo.InvariantCulture);
        if (format == EdiFormat.X12)
        {
            interchange.Header = interchange.Header.With(9, Time("yyMMdd")).With(10, Time("HHmm")).With(13, controlNumber);
            group.Header = FillGroup(group.Header!, controlNumber, time);
            return;
        }
        var stamp = new Element([[Time(SegmentReader.IsVersion4(interchange.Header) ? "yyyyMMdd" : "yyMMdd"), Time("HHmm")]]);
        interchange.Header = interchange.Header.With(4, stamp).With(5, controlNumber);
        if (group.Header is { } header) group.Header = header.With(4, stamp).With(5, controlNumber);
    }

    /// <summary>Versions before 4010 have six digits in the date of a group.</summary>
    internal static Segment FillGroup(Segment gs, string controlNumber, DateTime time) =>
        gs.With(4, time.ToString(gs.Text(4).Length == 6 ? "yyMMdd" : "yyyyMMdd", CultureInfo.InvariantCulture))
            .With(5, time.ToString("HHmm", CultureInfo.InvariantCulture)).With(6, controlNumber);

    private static Interchange Read(string header, EdiFormat format)
    {
        try
        {
            using var source = new CharSource(header, Limits.SegmentCharacters);
            var reader = new SegmentReader(source, expected: format);
            var first = reader.Read()!;
            var delimiters = reader.Delimiters;
            var group = reader.Read();
            if (reader.Read() is not null || group is null && format == EdiFormat.X12 || group is not null && group.Id != Level.Of(format)[1].Header)
                throw new InvalidDataException(format == EdiFormat.X12 ? "It needs one ISA and one GS segment." : "It needs one UNB segment, and UNA before it or UNG after it if you use them.");
            return new Interchange
            {
                Header = first, Groups = [new Group { Header = group }], Delimiters = delimiters with { EndsWithLineBreak = delimiters.LineBreak.Length > 0 }
            };
        }
        catch (InvalidDataException error) { throw new ArgumentException("Header is not valid. " + error.Message, "Header"); }
    }
}

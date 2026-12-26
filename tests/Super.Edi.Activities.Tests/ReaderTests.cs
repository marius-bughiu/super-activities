using System.Text;
using Xunit;

namespace Super.Edi.Activities.Tests;

public sealed class ReaderTests
{
    [Theory]
    [InlineData('*', ':', '~', "")]
    [InlineData('|', '>', '\n', "")]
    [InlineData('\u001D', '\u001F', '\r', "\n")]
    public void X12DelimitersAndLineBreaksComeFromTheIsa(char element, char component, char segment, string lineBreak)
    {
        var text = Make.X12.Replace("~\r\n", segment + lineBreak).Replace(':', component).Replace('*', element);
        var document = Make.Read(text);
        var found = document.Interchanges[0].Delimiters;
        Assert.Equal((element, component, segment, '^', lineBreak), (found.Element, found.Component, found.Segment, found.Repetition, found.LineBreak));
        Assert.Equal("PO-1001", document.Interchanges[0].Groups[0].Transactions[0].Segments[0].Text(3));
        Assert.Equal(text, document.ToText());
    }

    [Theory]
    [InlineData("UNB+UNOA:3+A+B+261201:0930+1'UNH+1+X:1'FTX+a?+b?:c?'d??'UNT+3+1'UNZ+1+1'", "a+b:c'd?")]
    [InlineData("UNA:*,! ;UNB*UNOA:3*A*B*261201:0930*1;UNH*1*X:1;FTX*a!*b!:c!;d!!;UNT*3*1;UNZ*1*1;", "a*b:c;d!")]
    [InlineData("UNB\u001DUNOB\u001F2\u001DA\u001DB\u001D261201\u001F0930\u001D1\u001CUNH\u001D1\u001DX\u001F1\u001C" + "FTX\u001Da+b:c'd?\u001CUNT\u001D3\u001D1\u001CUNZ\u001D1\u001D1\u001C", "a+b:c'd?")]
    public void EdifactDelimitersComeFromTheUnaOrAreTheDefaults(string text, string value)
    {
        var document = Make.Read(text);
        Assert.Equal(value, document.Interchanges[0].Groups[0].Transactions[0].Segments[0].Text(1));
        Assert.Equal(text, document.ToText());
    }

    [Fact]
    public void ElementsKeepEmptyPartsComponentsAndRepetitions()
    {
        const string line = "REF*a:b^c^^:d*:*^**";
        var text = Make.X12.Replace("BEG*00*NE*PO-1002**20261201", line);
        var document = Make.Read(text);
        var segment = document.Interchanges[0].Groups[0].Transactions[1].Segments[0];
        Assert.Equal(5, segment.Elements.Count);
        Assert.Equal(["a,b", "c", "", ",d"], segment[1].Repetitions.Select(one => string.Join(",", one)));
        Assert.Equal(["", ""], segment[2].Repetitions[0]);
        Assert.Equal(2, segment[3].Repetitions.Count);
        Assert.Equal(text, document.ToText());
    }

    [Theory]
    [InlineData("UNOA:4", "a*b", 2)]
    [InlineData("UNOA:3", "a*b", 1)]
    [InlineData("UNOA:4", "a?*b", 1)]
    public void EdifactRepeatsElementsSinceSyntaxVersion4(string syntax, string value, int repetitions)
    {
        var text = $"UNB+{syntax}+A*+B+20261201:0930+1'UNH+1+X:1'FTX+{value}'UNT+3+1'UNZ+1+1'";
        var document = Make.Read(text);
        Assert.Equal("A*", document.Interchanges[0].Header.Text(2));
        Assert.Equal(repetitions, document.Interchanges[0].Groups[0].Transactions[0].Segments[0][1].Repetitions.Count);
        Assert.Equal(text, document.ToText());
    }

    [Fact]
    public void AnElderX12VersionHasNoRepetitionSeparator()
    {
        var text = Make.X12.Replace("*^*00501*", "*U*00401*").Replace("Blue cup", "Blue^cup");
        var document = Make.Read(text);
        Assert.Equal("Blue^cup", document.Interchanges[0].Groups[0].Transactions[0].Segments[4].Text(5));
        Assert.Equal(text, document.ToText());
    }

    [Fact]
    public void AFileCanContainInterchangesOfSeveralPartners()
    {
        var other = Make.X12.Replace("~\r\n", "\n").Replace('*', '|').Replace(':', '>');
        var document = Make.Read(Make.X12 + other);
        Assert.Equal(['*', '|'], document.Interchanges.Select(one => one.Delimiters.Element));
        Assert.Equal(Make.X12 + other, document.ToText());
        var groups = "UNB+UNOA:3+A+B+261201:0930+1'UNG+ORDERS+A+B+261201:0930+5+UN+D:96A'UNH+1+ORDERS:D'BGM+1'UNT+3+1'UNE+1+5'UNZ+1+1'";
        Assert.Equal(groups + Make.Edifact, Make.Read(groups + Make.Edifact).ToText());
    }

    [Fact]
    public void BlanksAroundAnInterchangeAreIgnored()
    {
        Assert.Equal(Make.X12, Make.Read("\uFEFF \r\n" + Make.X12 + " \u001A").ToText());
    }

    [Theory]
    [InlineData("", "does not start with")]
    [InlineData("hello", "does not start with")]
    [InlineData("UNH+1'", "does not start with")]
    [InlineData("ISA*00*", "Segment 1 (ISA): The input ends before the end of the segment.")]
    [InlineData("ISAAC", "ends before")]
    [InlineData("UNA:+", "Segment 1 (UNA): The input ends")]
    [InlineData("UNA::.? 'UNB:", "delimiters are not different")]
    [InlineData("UNA:+.?:'UNB+UNOC:4+A+B+20261201:0930+1'", "delimiters are not different")]
    [InlineData("UNA:+.? 'UIB+UNOA:4'", "Interactive EDIFACT")]
    [InlineData("UNA:+.? 'UNH+1'", "A UNB segment was expected")]
    public void AnInputWithoutAHeaderIsRefused(string text, string message) =>
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => Make.Read(text)).Message);

    [Theory]
    [InlineData("BEG*00*NE*PO-1001**20261201", "secret*1", "Segment 4: The segment does not start")]
    [InlineData("BEG*00*NE*PO-1001**20261201", "beg*secret", "Segment 4: The segment does not start")]
    [InlineData("BEG*00*NE*PO-1001**20261201", "BIN*6*secret", "Segment 4 (BIN): Binary data")]
    [InlineData("ST*850*0001", "N1*secret", "Segment 3 (N1): The segment is outside of a transaction.")]
    [InlineData("GS*PO*NORTHWIND*TESTCO*20261201*0930*42*X*005010~\r\n", "", "Segment 2 (ST): The transaction is outside of a group.")]
    [InlineData("IEA*1*000000042~\r\n", "IEA*1*000000042~\r\nN1*secret~", "Segment 18 (N1): The segment is outside")]
    [InlineData("IEA*1*000000042~\r\n", "IEA*1*000000042~\r\nIEA*1*000000042~\r\n", "Segment 18 (IEA): The interchange has no ISA segment.")]
    [InlineData("IEA*1*000000042~\r\n", "IEA*1*secret", "Segment 17 (IEA): The input ends")]
    public void AnErrorNamesThePlaceAndNeverTheContent(string old, string changed, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => Make.Read(Make.X12.Replace(old, changed)));
        Assert.StartsWith(message, error.Message);
        Assert.DoesNotContain("secret", error.ToString());
    }

    [Theory]
    [InlineData("SE*9*0001", "SE*8*0001", 11, "SE", 1, "42/0001", "The count is wrong. The transaction has 9 segments.")]
    [InlineData("SE*9*0001", "SE*secret*0001", 11, "SE", 1, "42/0001", "The count is wrong.")]
    [InlineData("SE*9*0001", "SE*9*secret", 11, "SE", 2, "42/0001", "The control number differs from the ST segment 3.")]
    [InlineData("SE*9*0001~\r\n", "", 10, "PO1", 0, "42/0001", "The SE segment of the transaction is missing.")]
    [InlineData("SE*4*0002~\r\n", "", 14, "PO1", 0, "42/0002", "The SE segment of the transaction is missing.")]
    [InlineData("0002", "0001", 12, "ST", 2, "42/0001", "The control number occurs twice in this group.")]
    [InlineData("GE*2*42", "GE*3*42", 16, "GE", 1, null, "The count is wrong. The group has 2 transactions.")]
    [InlineData("GE*2*42", "GE*2*43", 16, "GE", 2, null, "The control number differs from the GS segment 2.")]
    [InlineData("IEA*1*000000042", "IEA*2*000000042", 17, "IEA", 1, null, "The count is wrong. The interchange has 1 groups.")]
    [InlineData("IEA*1*000000042", "IEA*1*42", 17, "IEA", 2, null, "The control number differs from the ISA segment 1.")]
    [InlineData("IEA*1*000000042~\r\n", "", 16, "GE", 0, null, "The IEA segment of the interchange is missing.")]
    [InlineData("NORTHWIND      *ZZ", "NORTHWIND*ZZ", 1, "ISA", 6, null, "The element does not have the fixed length.")]
    public void AWrongEnvelopeIsAnIssueWithItsPlace(string old, string changed, int segment, string id, int element, string? reference, string message)
    {
        var issues = new Issues();
        Make.Read(Make.X12.Replace(old, changed), issues);
        var row = Assert.Single(issues.ToTable().Rows.Cast<System.Data.DataRow>());
        Assert.Equal((segment, id, element, reference), (row["Segment"], row["SegmentId"], row["Element"] is int one ? one : 0, row["Reference"] as string));
        Assert.StartsWith(message, (string)row["Message"]);
        var error = Assert.Throws<InvalidDataException>(issues.ThrowIfAny);
        Assert.StartsWith($"Segment {segment} ({id})", error.Message);
        Assert.DoesNotContain("secret", error.Message + row["Message"]);
    }

    [Theory]
    [InlineData("UNT+9+1", "UNT+8+1", "UNT", 1)]
    [InlineData("UNT+9+1", "UNT+9+2", "UNT", 2)]
    [InlineData("UNZ+1+77", "UNZ+2+77", "UNZ", 1)]
    [InlineData("UNZ+1+77", "UNZ+1+7", "UNZ", 2)]
    public void AWrongEdifactEnvelopeIsAnIssue(string old, string changed, string id, int element)
    {
        var issues = new Issues();
        Make.Read(Make.Edifact.Replace(old, changed), issues);
        var row = Assert.Single(issues.ToTable().Rows.Cast<System.Data.DataRow>());
        Assert.Equal((id, element), (row["SegmentId"], row["Element"]));
    }

    [Fact]
    public void LeadingZerosOfCountsAndGroupsAreAllowedAndKept()
    {
        var text = Make.X12.Replace("SE*9*", "SE*0009*").Replace("GE*2*42", "GE*2*0042");
        Assert.Equal(text, Make.Read(text).ToText());
    }

    [Fact]
    public void ManyIssuesAreCountedButNotAllKept()
    {
        var issues = new Issues();
        Make.Read(Make.IsaStart + "000000042*0*T*:~GS*PO*A*B*20261201*0930*1*X*005010~"
            + string.Concat(Enumerable.Range(1, 3000).Select(at => $"ST*850*{at}~SE*9*{at}~")) + "GE*3000*1~IEA*1*000000042~", issues);
        // Every transaction keeps its first row.
        Assert.Equal((3000, 3000), (issues.Count, issues.ToTable().Rows.Count));
        for (int at = 0; at < 10; at++) issues.Add(1, "SE", 0, "1/1", "");
        Assert.Equal((3010, 3000), (issues.Count, issues.ToTable().Rows.Count));
        Assert.Contains("3009 more problems", Assert.Throws<InvalidDataException>(issues.ThrowIfAny).Message);
    }

    [Fact]
    public void ASegmentWithoutAnEndDoesNotFillTheMemory()
    {
        var text = Make.IsaStart + "000000042*0*T*:~" + "N1*" + new string('x', Limits.SegmentCharacters);
        Assert.Contains("longer than", Assert.Throws<InvalidDataException>(() => Make.Read(text)).Message);
    }

    [Fact]
    public void TheLimitAppliesToTextsAndFiles()
    {
        Assert.Contains("larger than 10 characters", Assert.Throws<InvalidDataException>(() => new CharSource(Make.X12, 10)).Message);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, Make.X12);
            using var source = new CharSource(path, Encoding.UTF8, 10);
            Assert.Contains("larger than 10 characters", Assert.Throws<InvalidDataException>(() => source.Read()).Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void HalfOfACharacterIsRefused() =>
        Assert.Throws<InvalidDataException>(() => Make.Read(Make.X12.Replace("Blue", "\uD83D")));

    [Fact]
    public void TheLongestSegmentCanBeWrittenAndReadAgain()
    {
        static string Text(int length) => Make.X12.Replace("Blue cup", new string('x', length - "PID*F****~".Length));
        var text = Text(Limits.SegmentCharacters);
        var document = Make.Read(text);
        Assert.Equal(text, document.ToText());
        Assert.Contains("longer than", Assert.Throws<InvalidDataException>(() => Make.Read(Text(Limits.SegmentCharacters + 1))).Message);
        var transaction = document.Interchanges[0].Groups[0].Transactions[0];
        transaction.Segments[4] = transaction.Segments[4].With(5, transaction.Segments[4].Text(5) + "x");
        Assert.Contains("(PID): The segment is longer than", Assert.Throws<InvalidDataException>(() => document.ToText()).Message);
    }

    [Theory]
    [InlineData('*')]
    [InlineData(':')]
    [InlineData('^')]
    public void ManyPartsOfOneSegmentSurviveTheTables(char separator)
    {
        var text = Make.X12.Replace("Blue cup", string.Join(separator, Enumerable.Repeat("x", 12_000)));
        Assert.Equal(text, DocumentTables.Read(DocumentTables.Write(Make.Read(text)), EdiFormat.X12).ToText());
    }
}

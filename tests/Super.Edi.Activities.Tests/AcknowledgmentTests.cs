using System.Activities;
using System.Data;
using Xunit;

namespace Super.Edi.Activities.Tests;

public sealed class AcknowledgmentTests
{
    private static readonly DateTime Time = new(2026, 12, 2, 8, 5, 0);

    private static (string Text, bool Accepted, DataTable Issues) X12(string text, string[]? rejected = null, X12AcknowledgmentType type = default, string? version = null, string number = "9")
    {
        var result = Make.Run(new CreateX12Acknowledgment
        {
            Text = text, Type = type, ControlNumber = number, Timestamp = Time, Version = version,
            RejectedReferences = new InArgument<IEnumerable<string>>(_ => rejected!)
        });
        return ((string)result["Acknowledgment"], (bool)result["IsAccepted"], (DataTable)result["Issues"]);
    }

    private static (string Text, bool Accepted) Contrl(string text, string[]? rejected = null, string? version = null)
    {
        var result = Make.Run(new CreateContrlAcknowledgment
        {
            Text = text, ControlNumber = "9", Timestamp = Time, Version = version, RejectedReferences = new InArgument<IEnumerable<string>>(_ => rejected!)
        });
        return ((string)result["Acknowledgment"], (bool)result["IsAccepted"]);
    }

    [Fact]
    public void AnAcceptedFileGetsA997()
    {
        var (text, accepted, issues) = X12(Make.X12.Replace("ISA*00*          *00*          ", "ISA*03*user      *01*secret    "));
        Assert.Equal("ISA*00*          *00*          *ZZ*TESTCO         *ZZ*NORTHWIND      *261202*0805*^*00501*000000009*0*T*:~\r\n"
            + "GS*FA*TESTCO*NORTHWIND*20261202*0805*9*X*005010~\r\nST*997*0001~\r\nAK1*PO*42~\r\n"
            + "AK2*850*0001~\r\nAK5*A~\r\nAK2*850*0002~\r\nAK5*A~\r\nAK9*A*2*2*2~\r\nSE*8*0001~\r\nGE*1*9~\r\nIEA*1*000000009~\r\n", text);
        Assert.True(accepted);
        Assert.Empty(issues.Rows);
        Make.Read(text);
    }

    [Fact]
    public void A999NamesTheVersionOfThePartner()
    {
        var (text, _, _) = X12(Make.X12.Replace("ST*850*0001", "ST*850*0001*GUIDE1"), ["0002"], X12AcknowledgmentType.Implementation999, "VERSION9");
        Assert.Contains("*X*VERSION9~\r\nST*999*0001*VERSION9~\r\nAK1*PO*42*005010~\r\nAK2*850*0001*GUIDE1~\r\nIK5*A~\r\nAK2*850*0002~\r\nIK5*R*5~\r\nAK9*P*2*2*1~\r\nSE*8*0001~", text);
        Assert.Contains("A 999 needs Version", Assert.Throws<ArgumentException>(() => X12(Make.X12, type: X12AcknowledgmentType.Implementation999)).Message);
    }

    [Theory]
    [InlineData("SE*9*0001", "SE*8*0001", "AK5*R*4~\r\nAK2*850*0002~\r\nAK5*A~\r\nAK9*P*2*2*1~")]
    [InlineData("SE*9*0001", "SE*9*0009", "AK5*R*3~")]
    [InlineData("SE*9*0001~\r\n", "", "AK5*R*2~")]
    [InlineData("0002", "0001", "AK5*A~\r\nAK2*850*0001~\r\nAK5*R*7~")]
    [InlineData("GE*2*42", "GE*3*42", "AK1*PO*42~\r\nAK9*R*3*2*0*5~")]
    [InlineData("GE*2*42", "GE*2*43", "AK1*PO*42~\r\nAK9*R*2*2*0*4~")]
    [InlineData("GE*2*42~\r\nIEA*1*000000042~\r\n", "", "AK1*PO*42~\r\nAK9*R*2*2*0*3~")]
    public void AWrongEnvelopeRejectsTheTransactionOrTheGroup(string old, string changed, string expected)
    {
        var (text, accepted, issues) = X12(Make.X12.Replace(old, changed));
        Assert.Contains(expected, text);
        Assert.False(accepted);
        Assert.NotEmpty(issues.Rows);
        Make.Read(text);
    }

    [Fact]
    public void IssuesOfYourMapRejectTheirTransactions()
    {
        var text = Make.X12.Replace("PO1*1*7*EA", "PO1*1*7*BX");
        var issues = (DataTable)Make.Run(new ParseX12 { Text = text, Map = Make.X12Map, FailOnIssues = false })["Issues"];
        var references = issues.Rows.Cast<DataRow>().Select(row => (string)row["Reference"]).Distinct().ToArray();
        Assert.Equal(["42/0002"], references);
        Assert.Contains("AK2*850*0002~\r\nAK5*R*5~", X12(text, references).Text);
    }

    [Fact]
    public void ARejectedReferenceMustNameOneTransaction()
    {
        Assert.Contains("Item 2 of RejectedReferences names no transaction", Assert.Throws<ArgumentException>(() => X12(Make.X12, ["0001", "7"])).Message);
        Assert.Contains("names several transactions", Assert.Throws<ArgumentException>(() => X12(Make.X12 + Make.X12, ["0001"])).Message);
        Assert.Contains("names no transaction", Assert.Throws<ArgumentException>(() => X12(Make.X12, [null!])).Message);
    }

    [Fact]
    public void AcknowledgmentsGetNoAnswer()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Equal("", Make.Run(new CreateX12Acknowledgment { Text = X12(Make.X12).Text, ControlNumber = "1", OutputPath = path })["Acknowledgment"]);
        Assert.False(File.Exists(path));
        Assert.Equal("", Contrl(Contrl(Make.Edifact).Text).Text);
    }

    [Fact]
    public void EveryInterchangeGetsItsOwnAnswer()
    {
        var text = X12(Make.X12 + Make.X12.Replace("NORTHWIND", "ALPINE   "), number: "000099").Text;
        var document = Make.Read(text);
        Assert.Equal(["000000099", "000000100"], document.Interchanges.Select(one => one.Header.Text(13)));
        Assert.Equal("ALPINE         ", document.Interchanges[1].Header.Text(8));
        Assert.Contains("too large", Assert.Throws<ArgumentException>(() => X12(Make.X12 + Make.X12, number: "999999999")).Message);
    }

    [Fact]
    public void AnAcceptedEdifactFileGetsAContrl()
    {
        var (text, accepted) = Contrl(Make.Edifact.Replace("+77'\nUNH", "+77+secret+++++1'\nUNH"));
        Assert.Equal("UNA:+.? '\nUNB+UNOC:3+TESTCO:14+NORTHWIND:14+261202:0805+9++++++1'\nUNH+1+CONTRL:D:3:UN'\nUCI+77+NORTHWIND:14+TESTCO:14+7'\n"
            + "UCM+1+ORDERS:D:96A:UN+7'\nUNT+4+1'\nUNZ+1+9'\n", text);
        Assert.True(accepted);
        Make.Read(text);
        Assert.Contains("CONTRL:X:Y'", Contrl(Make.Edifact, version: "X:Y").Text);
        text = Contrl(Make.Edifact.Replace("UNOC:3", "UNOC:4")).Text;
        Assert.Contains("+20261202:0805+9'\nUNH+1+CONTRL:4:1:UN'", text);
    }

    [Theory]
    [InlineData("UNT+9+1", "UNT+8+1", "UCI+77+NORTHWIND:14+TESTCO:14+7'\nUCM+1+ORDERS:D:96A:UN+4+29+UNT'")]
    [InlineData("UNT+9+1", "UNT+9+2", "UCM+1+ORDERS:D:96A:UN+4+28+UNT'")]
    [InlineData("UNZ+1+77", "UNZ+2+77", "UCI+77+NORTHWIND:14+TESTCO:14+4+29+UNZ'\nUNT+3+1'")]
    [InlineData("UNZ+1+77'\n", "", "UCI+77+NORTHWIND:14+TESTCO:14+4+13+UNZ'\nUNT+3+1'")]
    [InlineData("+77'\nUNH", "+'\nUNH", "UCI++NORTHWIND:14+TESTCO:14+4+28+UNZ'\nUNT+3+1'")]
    public void AWrongEdifactEnvelopeIsRejectedAtItsLevel(string old, string changed, string expected)
    {
        var (text, accepted) = Contrl(Make.Edifact.Replace(old, changed));
        Assert.Contains(expected, text);
        Assert.False(accepted);
    }

    [Fact]
    public void GroupsAndOwnRejectionsAppearInAContrl()
    {
        const string text = "UNB+UNOA:3+A+B+261201:0930+1'UNG+X+GA+GB+261201:0930+5+UN+D:1'UNH+1+X:D:1:UN'UNT+2+1'UNH+2+X:D:1:UN'UNT+2+2'UNE+2+5'"
            + "UNG+X+GA+GB+261201:0930+6+UN+D:1'UNH+3+X:D:1:UN'UNT+2+3'UNE+9+6'UNZ+2+1'";
        Assert.Contains("UCI+1+A+B+7'UCF+5+GA+GB+7'UCM+1+X:D:1:UN+7'UCM+2+X:D:1:UN+4+18'UCF+6+GA+GB+4+29+UNE'UNT+7+1'", Contrl(text, ["5/2"]).Text);
    }

    [Fact]
    public void AnUnreadableFileIsAnErrorAndNoAcknowledgment() =>
        Assert.Throws<InvalidDataException>(() => X12(Make.X12.Replace("BEG*", "b*")));

    /// <summary>The steps in docs/edi.md.</summary>
    private static string[] ReferencesToReject(string text, string map)
    {
        var issues = (DataTable)Make.Run(new ParseX12 { Text = text, Map = map, FailOnIssues = false })["Issues"];
        return issues.Rows.Cast<DataRow>().Select(row => row["Reference"]).OfType<string>().Distinct().ToArray();
    }

    [Fact]
    public void ManyIssuesDoNotHideARejectedTransaction()
    {
        const string map = """{"transaction":"1","segments":[{"id":"BEG","fields":{"Number":1}}]}""";
        var many = string.Concat(Enumerable.Repeat("REF*x~", Limits.Issues + 500));
        var text = Make.IsaStart + $"000000042*0*T*:~GS*PO*A*B*20261201*0930*7*X*005010~ST*1*0001~BEG*1~{many}SE*{Limits.Issues + 503}*0001~"
            + "ST*1*0002~BEG*2~SE*3*0002~ST*1*0003~BEG*3~REF*x~REF*y~SE*5*0003~GE*3*7~IEA*1*000000042~";
        var references = ReferencesToReject(text, map);
        Assert.Equal(["7/0001", "7/0003"], references);
        Assert.Contains("AK2*1*0001~AK5*R*5~AK2*1*0002~AK5*A~AK2*1*0003~AK5*R*5~AK9*P*3*3*1~", X12(text, references).Text);
        // The table keeps its limit apart from the first row of each transaction.
        Assert.Equal(Limits.Issues + 1, ((DataTable)Make.Run(new ParseX12 { Text = text, Map = map, FailOnIssues = false })["Issues"]).Rows.Count);
    }

    [Fact]
    public void ADuplicateNumberIsRejectedByItsReference()
    {
        var text = Make.X12.Replace("0002", "0001");
        var references = ReferencesToReject(text, Make.X12Map);
        Assert.Equal(["42/0001"], references);
        Assert.Contains("AK2*850*0001~\r\nAK5*R*5~\r\nAK2*850*0001~\r\nAK5*R*7~\r\nAK9*R*2*2*0~", X12(text, references).Text);
        Assert.Contains("AK5*R*5~\r\nAK2*850*0001~\r\nAK5*R*7~", X12(text, ["0001"]).Text);
        // The same reference in two interchanges can mean a transaction without a problem.
        Assert.Contains("split the input by interchange", Assert.Throws<ArgumentException>(() => X12(Make.X12 + Make.X12, ["42/0001"])).Message);
    }

    [Fact]
    public void GroupsOfOtherSendersAndVersionsGetTheirOwnGroup()
    {
        static string Group(string type, string sender, int number, string version) =>
            $"GS*{type}*{sender}*TESTCO*20261201*0930*{number}*X*{version}~\r\nST*850*0001~\r\nSE*2*0001~\r\nGE*1*{number}~\r\n";
        var isa = Make.X12[..Make.X12.IndexOf("GS*")];
        var text = isa + Group("PO", "DIVA", 1, "004010") + Group("IN", "DIVB", 2, "005010") + Group("PO", "DIVA", 3, "004010") + Group("PO", "DIVA", 4, "005010") + "IEA*4*000000042~\r\n";
        var answer = X12(text + Make.X12).Text;
        Assert.Contains("GS*FA*TESTCO*DIVA*20261202*0805*9*X*004010~\r\nST*997*0001~\r\nAK1*PO*1~", answer);
        Assert.Contains("ST*997*0002~\r\nAK1*PO*3~", answer);
        Assert.Contains("GE*2*9~\r\nGS*FA*TESTCO*DIVB*20261202*0805*10*X*005010~\r\nST*997*0001~\r\nAK1*IN*2~", answer);
        Assert.Contains("GS*FA*TESTCO*DIVA*20261202*0805*11*X*005010~\r\nST*997*0001~\r\nAK1*PO*4~", answer);
        Assert.Contains("IEA*3*000000009~", answer);
        // The next interchange goes on after the groups.
        Assert.Contains("GS*FA*TESTCO*NORTHWIND*20261202*0805*12*X*005010~", answer);
        Assert.Equal(["000000009", "000000012"], Make.Read(answer).Interchanges.Select(one => one.Header.Text(13)));
        Assert.Equal(2, Make.Read(X12(text, version: "V").Text).Interchanges[0].Groups.Count);
        Assert.Contains("too large", Assert.Throws<ArgumentException>(() => X12(text, number: "999999998")).Message);
    }

    [Theory]
    [InlineData("NORTHWIND      *ZZ*TEST", "NORTHWIND*ZZ*TEST", 6)]
    [InlineData("GE*2*42~\r\nIEA*1", "GE*2*42~\r\nGS*PO*A*B*20261201*0930*43*X*005010~\r\nGE*0*43~\r\nIEA*2", 0)]
    [InlineData("GE*2*42~\r\nIEA*1", "GE*2*42~\r\nGS*PO*A*B*20261201*0930*0042*X*005010~\r\nST*850*0001~\r\nSE*2*0001~\r\nGE*1*42~\r\nIEA*2", 6)]
    public void IsAcceptedIsFalseForEveryIssue(string old, string changed, int element)
    {
        var (text, accepted, issues) = X12(Make.X12.Replace(old, changed));
        Assert.False(accepted);
        Assert.Equal(element > 0 ? element.ToString() : "", Make.Column(issues, "Element"));
        Assert.Contains("AK9*A*2*2*2~", text);
        Assert.Equal(element == 0, text.Contains("AK9*R*0*0*0~"));
        Assert.Equal(changed.Contains("*0042*"), text.Contains("AK1*PO*0042~\r\nAK9*R*1*1*0*6~"));
    }

    [Fact]
    public void AContrlNumberCanHaveMoreThanNineDigits()
    {
        var text = (string)Make.Run(new CreateContrlAcknowledgment { Text = Make.Edifact + Make.Edifact, ControlNumber = "999999999", Timestamp = Time })["Acknowledgment"];
        Assert.Equal(["999999999", "1000000000"], Make.Read(text).Interchanges.Select(one => one.Header.Text(5)));
        Assert.Contains("too large", Assert.Throws<ArgumentException>(() => Make.Run(new CreateContrlAcknowledgment { Text = Make.Edifact + Make.Edifact, ControlNumber = new string('9', 14) })).Message);
    }
}

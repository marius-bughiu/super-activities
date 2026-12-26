using System.Data;
using System.Text;
using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class CamtTests : Folder
{
    private static string Balance(string code, string amount, string sign = "CRDT") =>
        $"""<Bal><Tp><CdOrPrtry><Cd>{code}</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{amount}</Amt><CdtDbtInd>{sign}</CdtDbtInd><Dt><Dt>2026-03-03</Dt></Dt></Bal>""";

    private static string Entry(string amount, string sign, string status = "<Cd>BOOK</Cd>", string more = "") =>
        $"""<Ntry><Amt Ccy="EUR">{amount}</Amt><CdtDbtInd>{sign}</CdtDbtInd><Sts>{status}</Sts><BookgDt><DtTm>2026-03-03T23:30:00+05:00</DtTm></BookgDt>{more}</Ntry>""";

    private static readonly string Simple = Document("053", "08", $"<Id>S1</Id>{Account}{Balance("OPBD", "10")}{Balance("CLBD", "15.50")}<TxsSummry><TtlNtries><NbOfNtries>2</NbOfNtries><Sum>6.5</Sum></TtlNtries><TtlCdtNtries><NbOfNtries>1</NbOfNtries><Sum>6</Sum></TtlCdtNtries><TtlDbtNtries><Sum>0.5</Sum></TtlDbtNtries></TxsSummry>\n" +
        Entry("6.00", "CRDT") + "\n" + Entry("0.5", "DBIT") + "<AddtlStmtInf>Note</AddtlStmtInf>");

    private const string Account = $"<Acct><Id><IBAN>{Iban}</IBAN></Id><Ccy>EUR</Ccy></Acct>";

    private static string Document(string kind, string version, string content, string header = "<GrpHdr><MsgId>M</MsgId></GrpHdr>")
    {
        var (message, part) = kind switch { "052" => ("BkToCstmrAcctRpt", "Rpt"), "053" => ("BkToCstmrStmt", "Stmt"), _ => ("BkToCstmrDbtCdtNtfctn", "Ntfctn") };
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.{kind}.001.{version}"><{message}>{header}
            <{part}>{content}</{part}></{message}></Document>
            """;
    }

    [Fact]
    public void ReadsBalancesAndTotals()
    {
        var (tables, format) = ReadBankStatement.Read(Save(Simple), null, null, default);
        Assert.Equal("camt.053.001.08", format);
        Assert.Equal(["S1", Iban, "EUR", 10.00m, 15.50m, 2, 6.00m, 0.50m, "Note"],
            tables.Statements.Values(0, "StatementId", "Account", "Currency", "OpeningBalance", "ClosingBalance", "TransactionCount", "BookedCredits", "BookedDebits", "Information"));
        // The day is the one that the bank wrote, also far from the time zone of the robot.
        Assert.Equal([new DateTime(2026, 3, 3), null, -0.50m, false], tables.Transactions.Values(1, "BookingDate", "ValueDate", "Amount", "IsReversal"));
        Assert.Equal("0.50", (-(decimal)tables.Transactions.Rows[1]["Amount"]).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // Old versions have the status and the parties at other places.
    [Theory]
    [InlineData("053", "02", "BOOK", "<Nm>Example A</Nm>", "BIC")]
    [InlineData("052", "08", "<Cd>BOOK</Cd>", "<Pty><Nm>Example A</Nm></Pty>", "BICFI")]
    [InlineData("054", "13", "<Cd>BOOK</Cd>", "<Pty><Nm>Example A</Nm></Pty>", "BICFI")]
    public void ReadsThePaymentsInsideAnEntry(string kind, string version, string status, string party, string bic)
    {
        string Payment(string id, string amount) => $"""
            <TxDtls><Refs><AcctSvcrRef>B{id}</AcctSvcrRef><PmtInfId>BATCH</PmtInfId><InstrId>I{id}</InstrId><EndToEndId>E{id}</EndToEndId><MndtId>M{id}</MndtId></Refs>
            <AmtDtls><TxAmt><Amt Ccy="EUR">{amount}</Amt></TxAmt></AmtDtls>
            <RltdPties><Dbtr>{party}</Dbtr><DbtrAcct><Id><IBAN>{OtherIban}</IBAN></Id></DbtrAcct></RltdPties>
            <RltdAgts><DbtrAgt><FinInstnId><{bic}>TESTFRPP</{bic}></FinInstnId></DbtrAgt></RltdAgts>
            <RmtInf><Ustrd>One</Ustrd><Ustrd>Two</Ustrd><Strd><CdtrRefInf><Ref>RF10INV2026001</Ref></CdtrRefInf></Strd></RmtInf></TxDtls>
            """;
        string Code = "<BkTxCd><Domn><Cd>PMNT</Cd><Fmly><Cd>RCDT</Cd><SubFmlyCd>ESCT</SubFmlyCd></Fmly></Domn><Prtry><Cd>NTRF</Cd></Prtry></BkTxCd>";
        var tables = Statement(Document(kind, version, $"<Id>S1</Id>{Account}" +
            Entry("3.00", "CRDT", status, $"{Code}<NtryDtls>{Payment("1", "1.00")}{Payment("2", "2.00")}</NtryDtls>") + Entry("1.00", "CRDT", status, $"{Code}<NtryDtls>{Payment("3", "1.00")}</NtryDtls>")));
        string[] columns = ["CustomerReference", "BankReference", "BatchReference", "InstructionReference", "MandateReference", "DebtorName", "DebtorAccount", "DebtorBank", "Remittance", "CreditorReference"];
        object[] Expected(string id) => ["E" + id, "B" + id, "BATCH", "I" + id, "M" + id, "Example A", OtherIban, "TESTFRPP", "One\nTwo", "RF10INV2026001"];
        // Two payments in one entry stay apart. The entry itself does not pretend to have one of their references.
        Assert.Equal([2, 3.00m, "PMNT-RCDT-ESCT", "NTRF", null, null], tables.Transactions.Values(0, "DetailCount", "Amount", "IsoTransactionCode", "BankTransactionCode", "CustomerReference", "DebtorName"));
        Assert.Equal(Expected("3"), tables.Transactions.Values(1, columns));
        Assert.Equal(3, tables.Details.Rows.Count);
        Assert.Equal(Expected("2"), tables.Details.Values(1, columns));
        Assert.Equal([1, 1, 2, 2.00m, "EUR"], tables.Details.Values(1, "Statement", "Transaction", "Detail", "Amount", "Currency"));
    }

    [Theory]
    [InlineData("2026-03-03", true)]
    [InlineData("2026-03-03+01:00", true)]
    [InlineData("2026-03-03T00:00:00Z", true)]
    [InlineData("2026-03-03T23:59:59.999-14:00", true)]
    [InlineData("2026-03-03T24:00:00", true)]
    [InlineData("2026-03-03T24:00:00.1", false)]
    [InlineData("2026-03-03T24:01:00", false)]
    [InlineData("2026-03-03T9:00:00", false)]
    [InlineData("2026-03-03Z+01:00", false)]
    public void ChecksTheWholeDate(string text, bool valid) => Assert.Equal(valid ? new DateTime(2026, 3, 3) : null, Dates.Iso(text));

    // Without an XML declaration, a file can start with any number of spaces and empty lines.
    [Fact]
    public void SpacesBeforeTheDocumentDoNotHideTheFormat()
    {
        var text = new string('\n', 5000) + Simple[Simple.IndexOf("<Document", StringComparison.Ordinal)..];
        Assert.Equal(2, Statement(text).Transactions.Rows.Count);
        Assert.Contains("does not start like", Error(new string(' ', 100)));
    }

    [Fact]
    public void PendingEntriesDoNotCountForTheBalance()
    {
        var tables = Statement(Simple.Replace("<AddtlStmtInf>", Entry("99.00", "DBIT", "<Cd>PDNG</Cd>") + "<AddtlStmtInf>")
            .Replace("<NbOfNtries>2<", "<NbOfNtries>3<").Replace("<Sum>6.5<", "<Sum>105.5<").Replace("<Sum>0.5<", "<Sum>99.5<"));
        Assert.Equal("Pending", tables.Transactions.Rows[2]["Status"]);
        Assert.Equal(0.50m, tables.Statements.Rows[0]["BookedDebits"]);
    }

    // The totals and the closing balance of a statement with several pages do not belong to one page.
    [Theory]
    [InlineData("<StmtPgntn><PgNb>1</PgNb><LastPgInd>false</LastPgInd></StmtPgntn>", "<GrpHdr/>", true)]
    [InlineData("<StmtPgntn><PgNb>1</PgNb><LastPgInd>true</LastPgInd></StmtPgntn>", "<GrpHdr/>", false)]
    [InlineData("", "<GrpHdr><MsgPgntn><PgNb>2</PgNb><LastPgInd>true</LastPgInd></MsgPgntn></GrpHdr>", true)]
    [InlineData("", "<GrpHdr/>", false)]
    public void OnlyACompleteStatementIsCompared(string page, string header, bool accepted)
    {
        var text = Document("053", "08", $"<Id>S1</Id>{page}{Account}{Balance("OPBD", "10")}{Balance("CLBD", "20")}" + Entry("6.00", "CRDT"), header);
        if (accepted) Assert.Equal(1, Statement(text).Transactions.Rows.Count);
        else Assert.Contains("do not add up", Error(text));
    }

    [Theory]
    [InlineData("15.50</Amt>", "15.51</Amt>", "line 3: In the element that starts here: The opening balance and the booked entries do not add up")]
    [InlineData("<NbOfNtries>2<", "<NbOfNtries>3<", "line 3: In the element that starts here: TxsSummry/TtlNtries/NbOfNtries does not match")]
    [InlineData("<Sum>6.5<", "<Sum>6.51<", "TxsSummry/TtlNtries/Sum does not match")]
    [InlineData("<Sum>0.5<", "<Sum>SECRET<", "TxsSummry/TtlDbtNtries/Sum does not match")]
    [InlineData("Ccy=\"EUR\">6.00", "Ccy=\"USD\">6.00", "line 4: In the element that starts here: The entry has another currency")]
    [InlineData("Ccy=\"EUR\">6.00", "Ccy=\"SECRET\">6.00", "line 4: In the element that starts here: Amt is not an amount")]
    [InlineData(" Ccy=\"EUR\">6.00", ">6.00", "line 4: In the element that starts here: Amt has no currency")]
    [InlineData(">6.00<", ">6.001<", "line 4: In the element that starts here: Amt is not an amount")]
    [InlineData(">6.00<", ">-6.00<", "Amt is not an amount")]
    [InlineData(">6.00<", ">6E0<", "Amt is not an amount")]
    [InlineData(">6.00<", ">6,00<", "Amt is not an amount")]
    [InlineData("<Ccy>EUR</Ccy>", "<Ccy>USD</Ccy>", "A balance has another currency")]
    [InlineData("0.5</Amt><CdtDbtInd>DBIT", "0.5</Amt><CdtDbtInd>SECRET", "line 5: In the element that starts here: CdtDbtInd must be CRDT or DBIT")]
    [InlineData("0.5</Amt><CdtDbtInd>DBIT</CdtDbtInd>", "0.5</Amt><CdtDbtInd>DBIT</CdtDbtInd><CdtDbtInd>CRDT</CdtDbtInd>", "CdtDbtInd appears twice")]
    [InlineData("<Cd>BOOK</Cd>", "<Cd>SECRET</Cd>", "Sts is not a known status")]
    [InlineData("2026-03-03T23:30:00+05:00", "2026-02-30T23:30:00", "BookgDt is not a date")]
    [InlineData("T23:30:00+05:00", "T99:30:00", "BookgDt is not a date")]
    [InlineData("T23:30:00+05:00", "T23:60:00", "BookgDt is not a date")]
    [InlineData("T23:30:00+05:00", "T24:00:01", "BookgDt is not a date")]
    [InlineData("T23:30:00+05:00", "T23:30:00+14:01", "BookgDt is not a date")]
    [InlineData("<Id>S1</Id>", "", "Id is missing")]
    [InlineData("<IBAN>DE97999999990000012345</IBAN>", "", "The account has no number")]
    [InlineData("<Cd>CLBD</Cd>", "<Cd>OPBD</Cd>", "There are different balances of the type OPBD")]
    [InlineData("camt.053.001.08", "camt.053.001.01", "line 2: The version camt.053.001.01 is not supported")]
    [InlineData("camt.053.001.08", "camt.053.001.14", "is not supported")]
    [InlineData("camt.053.001.08", "pain.001.001.09", "The file is a pain.001 message")]
    [InlineData("urn:iso:std", "urn:SECRET", "The root element must be the Document")]
    [InlineData("<GrpHdr><MsgId>M</MsgId></GrpHdr>", "<Other/>", "The message has an unknown element")]
    [InlineData("<AddtlStmtInf>Note</AddtlStmtInf>", "<Acct/>", "An element is not at its place after the entries")]
    [InlineData("<AddtlStmtInf>Note</AddtlStmtInf>", "SECRET", "There is text where an element must be")]
    [InlineData("<AddtlStmtInf>Note</AddtlStmtInf>", "<a:Ntry xmlns:a='x'/>", "An element has another namespace")]
    [InlineData("</Ntry>", "</SECRET>", "The XML is not valid at position")]
    [InlineData("</Document>", "", "The XML is not valid at position")]
    [InlineData("</Document>", "</Document><Document/>", "The XML is not valid at position")]
    [InlineData("</BkToCstmrStmt>", "</BkToCstmrStmt><BkToCstmrStmt/>", "The document has a second message")]
    public void AContradictionNamesTheLineAndNoValue(string old, string changed, string expected)
    {
        Assert.Contains(old, Simple);
        Assert.Contains(expected, Error(Simple.Replace(old, changed)));
    }

    [Fact]
    public void TheSameStatementTwiceIsAnError()
    {
        int start = Simple.IndexOf("<Stmt>", StringComparison.Ordinal), end = Simple.IndexOf("</BkToCstmrStmt>", StringComparison.Ordinal);
        var twice = Simple.Insert(end, Simple[start..end]);
        Assert.Contains("The same Id was used before", Error(twice));
        Assert.Equal(2, Statement(twice.Insert(twice.LastIndexOf("<Id>S1</Id>", StringComparison.Ordinal) + 5, "2")).Statements.Rows.Count);
    }

    // A document type can read files, call servers and expand to gigabytes.
    [Theory]
    [InlineData("<!DOCTYPE Document [<!ENTITY x SYSTEM 'file:///etc/hosts'>]>")]
    [InlineData("<!DOCTYPE Document SYSTEM 'http://127.0.0.1:9/x.dtd'>")]
    [InlineData("<!DOCTYPE Document [<!ENTITY a 'aaaaaaaaaa'><!ENTITY b '&a;&a;&a;&a;'>]>")]
    public void ADocumentTypeIsNeverRead(string type) =>
        Assert.Contains("or it has a document type definition", Error(Simple.Replace("\n<Document", "\n" + type + "<Document").Replace("Note", type.Contains("x SYSTEM") ? "&x;" : "Note")));

    [Fact]
    public void ReadsOtherEncodingsOfXml()
    {
        File.WriteAllText(At("a.xml"), Simple.Replace("UTF-8", "UTF-16"), Encoding.Unicode);
        Assert.Equal(2, ReadBankStatement.Read(At("a.xml"), null, null, default).Tables.Transactions.Rows.Count);
        File.WriteAllText(At("b.xml"), Simple.Replace("Note", "Grüße"), new UTF8Encoding(true));
        Assert.Equal("Grüße", ReadBankStatement.Read(At("b.xml"), null, null, default).Tables.Statements.Rows[0]["Information"]);
    }

    // Deep nesting took minutes before there was a limit. It can also end the process.
    [Fact]
    public void DeepNestingIsAnError()
    {
        string Nested(int depth) => Simple.Replace("<AddtlStmtInf>Note</AddtlStmtInf>", $"<SplmtryData>{string.Concat(Enumerable.Repeat("<a>", depth))}{string.Concat(Enumerable.Repeat("</a>", depth))}</SplmtryData>");
        Assert.Equal(2, Statement(Nested(90)).Transactions.Rows.Count);
        Assert.Contains("line 5: The elements are nested more than 100 times", Error(Nested(200_000)));
    }
}

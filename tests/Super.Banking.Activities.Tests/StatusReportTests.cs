using System.Data;
using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class StatusReportTests : Folder
{
    internal static string Report(string group, string batches, string version = "10") => $"""
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:pain.002.001.{version}"><CstmrPmtStsRpt><GrpHdr><MsgId>ANSWER</MsgId></GrpHdr>
        <OrgnlGrpInfAndSts><OrgnlMsgId>RUN-1</OrgnlMsgId><OrgnlMsgNmId>pain.001.001.09</OrgnlMsgNmId>{group}</OrgnlGrpInfAndSts>
        {batches}</CstmrPmtStsRpt></Document>
        """;

    private static string Batch(string status, string payments) => $"<OrgnlPmtInfAndSts><OrgnlPmtInfId>BATCH</OrgnlPmtInfId>{status}{payments}</OrgnlPmtInfAndSts>";

    private static string Payment(string id, string status, string more = "") =>
        $"<TxInfAndSts><OrgnlInstrId>I{id}</OrgnlInstrId><OrgnlEndToEndId>E{id}</OrgnlEndToEndId>{status}{more}</TxInfAndSts>";

    private const string Reason = "<StsRsnInf><Rsn><Cd>AC04</Cd></Rsn><AddtlInf>Closed</AddtlInf><AddtlInf>Account</AddtlInf></StsRsnInf><StsRsnInf><Rsn><Prtry>X1</Prtry></Rsn></StsRsnInf>";

    private StatusReport Read(string text)
    {
        using var file = File.OpenRead(Save(text));
        return StatusReport.Read(file, default);
    }

    [Theory]
    [InlineData("03")]
    [InlineData("10")]
    public void ReadsEveryLevel(string version)
    {
        var report = Read(Report("<GrpSts>PART</GrpSts>", Batch("", Payment("1", "<TxSts>RJCT</TxSts>",
            Reason + $"<AcctSvcrRef>B1</AcctSvcrRef><OrgnlTxRef><Amt><InstdAmt Ccy=\"EUR\">12.5</InstdAmt></Amt><CdtrAcct><Id><IBAN>{Iban}</IBAN></Id></CdtrAcct></OrgnlTxRef>") + Payment("2", "")), version));
        Assert.Equal(("RUN-1", "PART", true), (report.OriginalMessageId, report.GroupStatus, report.HasRejections));
        Assert.Equal(3, report.Statuses.Rows.Count);
        string[] all = [.. report.Statuses.Columns.Cast<DataColumn>().Select(column => column.ColumnName)];
        Assert.Equal(["File", null, null, null, "PART", null, null, null, null, null], report.Statuses.Values(0, all));
        Assert.Equal(["Payment", "BATCH", "E1", "I1", "RJCT", "AC04,X1", "Closed\nAccount", 12.50m, "EUR", "B1"], report.Statuses.Values(1, all));
        // The bank gave no status for this payment, so the row has none.
        Assert.Equal(["Payment", "BATCH", "E2", "I2", null, null, null, null, null, null], report.Statuses.Values(2, all));
    }

    [Theory]
    [InlineData("ACCP", "ACSC", false)]
    [InlineData("RCVD", "PDNG", false)]
    [InlineData("PART", "ACCP", true)]
    [InlineData("PDNG", "RJCT", true)]
    [InlineData("RJCT", "RJCT", true)]
    [InlineData("PDNG", "CANC", true)]
    [InlineData("PDNG", "BLCK", true)]
    public void EveryRejectionIsSeen(string group, string payment, bool rejected) =>
        Assert.Equal(rejected, Read(Report($"<GrpSts>{group}</GrpSts>", Batch("", Payment("1", $"<TxSts>{payment}</TxSts>")))).HasRejections);

    // A reason alone, such as a closed account, must not look like a payment without a rejection.
    [Fact]
    public void EveryPaymentNeedsAStatusSomewhere()
    {
        const string status = "<PmtInfSts>PDNG</PmtInfSts>";
        foreach (var batches in new[]
        {
            Batch("", Payment("1", "", Reason)), Batch("", Payment("1", "")), Batch(Reason, ""), Batch("", ""),
            Batch("", Payment("1", "<TxSts>PDNG</TxSts>") + Payment("2", "")), Batch(status, "") + Batch("", Payment("1", ""))
        })
        {
            Assert.Contains("It has no status, and neither has a level above it", Assert.Throws<InvalidDataException>(() => Read(Report("", batches))).Message);
            Read(Report("<GrpSts>PDNG</GrpSts>", batches));
        }
        Assert.Contains("The report has no status", Assert.Throws<InvalidDataException>(() => Read(Report(Reason, ""))).Message);
        // The level above or the one below has the status that belongs to the reason.
        Assert.False(Read(Report("", Batch(status, Payment("1", "", Reason)))).HasRejections);
        Assert.True(Read(Report(Reason, Batch(Reason, Payment("1", "<TxSts>RJCT</TxSts>")))).HasRejections);
    }

    [Fact]
    public void WrongReportsFail()
    {
        string Fail(string text)
        {
            var message = Assert.Throws<InvalidDataException>(() => Read(text)).Message;
            Assert.DoesNotContain("SECRET", message);
            return message;
        }
        Assert.Contains("The status of the file is not known", Fail(Report("<GrpSts>SECRET</GrpSts>", "")));
        Assert.Contains("The status of the payment contradicts the one above it", Fail(Report("<GrpSts>ACCP</GrpSts>", Batch("", Payment("1", "<TxSts>RJCT</TxSts>")))));
        Assert.Contains("The status of the payment contradicts", Fail(Report("<GrpSts>ACCP</GrpSts>", Batch("<PmtInfSts>PDNG</PmtInfSts>", Payment("1", "<TxSts>RJCT</TxSts>")))));
        Assert.Contains("The status of the payment contradicts", Fail(Report("<GrpSts>PART</GrpSts>", Batch("<PmtInfSts>RJCT</PmtInfSts>", Payment("1", "<TxSts>ACCP</TxSts>")))));
        Assert.Contains("The status of the batch contradicts", Fail(Report("<GrpSts>RJCT</GrpSts>", Batch("<PmtInfSts>ACSC</PmtInfSts>", ""))));
        Assert.Contains("The report has no status", Fail(Report("", "")));
        Assert.Contains("does not answer a pain.001", Fail(Report("<GrpSts>ACCP</GrpSts>", "").Replace("pain.001", "pain.008")));
        Assert.Contains("OrgnlMsgId is missing", Fail(Report("<GrpSts>ACCP</GrpSts>", "").Replace("RUN-1", "")));
        Assert.Contains("The file is a camt.053 message", Fail(Report("", "").Replace("pain.002", "camt.053")));
        Assert.Contains("The message has an unknown element", Fail(Report("<GrpSts>ACCP</GrpSts>", "<Other/>")));
        Assert.Contains("The XML is not valid", Fail("<!DOCTYPE a>" + Report("", "")));
    }
}

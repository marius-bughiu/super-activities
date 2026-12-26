using System.Data;

namespace Super.Banking.Activities;

/// <summary>Reads a pain.002 payment status report.</summary>
internal sealed class StatusReport
{
    // Codes of the external status lists of ISO 20022. A code that is not known here must not pass as accepted.
    private static readonly HashSet<string> Known = [.. ("ACCC ACCP ACFC ACIS ACPD ACSC ACSP ACTC ACWC ACWP BLCK CANC PART PATC PDNG PRES RCVD RJCT").Split(' ')];
    private static readonly HashSet<string> Accepted = ["ACTC", "ACCP", "ACSP", "ACSC", "ACWC"];
    private static readonly HashSet<string> Refused = ["RJCT", "CANC", "BLCK", "PART"];

    internal string OriginalMessageId { get; private set; } = "";
    internal string? GroupStatus { get; private set; }
    internal bool HasRejections { get; private set; }
    internal DataTable Statuses { get; } = new("Statuses")
    {
        Columns =
        {
            { "Level", typeof(string) }, { "BatchId", typeof(string) }, { "EndToEndId", typeof(string) }, { "InstructionId", typeof(string) }, { "Status", typeof(string) },
            { "ReasonCodes", typeof(string) }, { "ReasonText", typeof(string) }, { "Amount", typeof(decimal) }, { "Currency", typeof(string) }, { "BankReference", typeof(string) }
        }
    };

    internal static StatusReport Read(Stream file, CancellationToken cancellation)
    {
        using var reader = new IsoReader(file, "pain.002", 3, 15);
        if (reader.Element != "CstmrPmtStsRpt") throw BankFile.Fail(reader.Format, reader.Line, "The document must have the element CstmrPmtStsRpt.");
        reader.Enter();
        var report = new StatusReport();
        bool batches = false;
        while (reader.Element is { } name)
        {
            cancellation.ThrowIfCancellationRequested();
            int line = reader.Line;
            var node = reader.Take();
            switch (name)
            {
                case "GrpHdr" or "SplmtryData":
                    break;
                case "OrgnlGrpInfAndSts":
                    if (report.OriginalMessageId.Length > 0) throw node.Fail("OrgnlGrpInfAndSts appears twice.");
                    if (!node.Required("OrgnlMsgNmId").StartsWith("pain.001", StringComparison.Ordinal)) throw node.Fail("The report does not answer a pain.001 file.");
                    report.OriginalMessageId = node.Required("OrgnlMsgId");
                    report.GroupStatus = report.Add(node, "File", node.Text("GrpSts"), [], null);
                    break;
                case "OrgnlPmtInfAndSts":
                    if (report.OriginalMessageId.Length == 0) throw node.Fail("It comes before OrgnlGrpInfAndSts.");
                    batches = true;
                    report.ReadBatch(node, cancellation);
                    break;
                default:
                    throw BankFile.Fail(reader.Format, line, "The message has an unknown element.");
            }
        }
        reader.Leave();
        reader.End();
        if (!batches && report.GroupStatus is null) throw BankFile.Fail(reader.Format, 1, "The report has no status.");
        return report;
    }

    private void ReadBatch(IsoNode batch, CancellationToken cancellation)
    {
        var id = batch.Required("OrgnlPmtInfId");
        var status = Add(batch, "Batch", batch.Text("PmtInfSts"), [GroupStatus], id);
        // Without a status here or above it, a reason such as a closed account would not count as a rejection.
        const string missing = "It has no status, and neither has a level above it.";
        var parent = status ?? GroupStatus;
        var payments = batch.All("TxInfAndSts").ToList();
        if (parent is null && payments.Count == 0) throw batch.Fail(missing);
        foreach (var payment in payments)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Add(payment, "Payment", payment.Text("TxSts"), [status, GroupStatus], id) is null && parent is null) throw payment.Fail(missing);
        }
    }

    // A part without a status still gets a row if the bank gave a reason or if it is a payment.
    private string? Add(IsoNode node, string level, string? status, string?[] above, string? batch)
    {
        if (status is not null && !Known.Contains(status)) throw node.Fail($"The status of the {level.ToLowerInvariant()} is not known.");
        if (status == "RJCT" && above.Any(one => one is not null && Accepted.Contains(one)) || above.Any(one => one == "RJCT") && status is not (null or "RJCT"))
            throw node.Fail($"The status of the {level.ToLowerInvariant()} contradicts the one above it.");
        var reasons = node.All("StsRsnInf").ToList();
        if (status is null && reasons.Count == 0 && level != "Payment") return null;
        if (Statuses.Rows.Count == BankFile.MaxRows) throw node.Fail($"The report has more than {BankFile.MaxRows} statuses.");
        var path = node.Get("OrgnlTxRef/Amt/InstdAmt") is null ? null : "OrgnlTxRef/Amt/InstdAmt";
        (decimal Value, string Currency)? amount = path is null ? null : node.Amount(path);
        string? Join(IEnumerable<string?> parts, char separator) => string.Join(separator, parts.Where(part => part is not null)) is { Length: > 0 } text ? text : null;
        Statuses.Rows.Add(level, batch, level == "Payment" ? node.Text("OrgnlEndToEndId") : null, level == "Payment" ? node.Text("OrgnlInstrId") : null, status,
            Join(reasons.Select(reason => reason.First("Rsn/Cd", "Rsn/Prtry")), ','), Join(reasons.SelectMany(reason => reason.All("AddtlInf")).Select(text => text.Value), '\n'),
            amount?.Value, amount?.Currency, level == "Payment" ? node.Text("AcctSvcrRef") : null);
        if (status is not null && Refused.Contains(status)) HasRejections = true;
        return status;
    }
}

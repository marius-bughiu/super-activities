using System.Globalization;

namespace Super.Banking.Activities;

/// <summary>Reads camt.052 reports, camt.053 statements and camt.054 notifications, one entry at a time.</summary>
internal static class Camt
{
    internal static string Read(Stream file, StatementTables tables, CancellationToken cancellation)
    {
        using var reader = new IsoReader(file, "camt.052 camt.053 camt.054", 2, 13);
        var (message, part) = reader.Name switch
        {
            "camt.052" => ("BkToCstmrAcctRpt", "Rpt"),
            "camt.053" => ("BkToCstmrStmt", "Stmt"),
            _ => ("BkToCstmrDbtCdtNtfctn", "Ntfctn")
        };
        if (reader.Element != message) throw BankFile.Fail(reader.Format, reader.Line, $"The document must have the element {message}.");
        reader.Enter();
        var ids = new HashSet<(string, string?)>();
        IsoNode? pages = null;
        while (reader.Element is { } name)
        {
            if (name == part) ReadPart(reader, tables, ids, pages, cancellation);
            // Old versions number the pages of the message and not of each statement.
            else if (name == "GrpHdr") pages = reader.Take().Get("MsgPgntn");
            else if (name == "SplmtryData") reader.Take();
            else throw BankFile.Fail(reader.Format, reader.Line, "The message has an unknown element.");
        }
        reader.Leave();
        reader.End();
        if (ids.Count == 0) throw BankFile.Fail(reader.Format, reader.Line, $"The message has no {part}.");
        return reader.Format;
    }

    private static void ReadPart(IsoReader reader, StatementTables tables, HashSet<(string, string?)> ids, IsoNode? pages, CancellationToken cancellation)
    {
        int line = reader.Line;
        var head = new IsoNode(new(reader.Namespace + "Head"), line, reader.Format);
        reader.Enter();
        while (reader.Element is { } name && name is not ("Ntry" or "AddtlStmtInf" or "AddtlRptInf" or "AddtlNtfctnInf" or "SplmtryData"))
            head.Element.Add(reader.Take().Element);

        var id = head.Required("Id");
        pages = head.Get("StmtPgntn") ?? head.Get("RptPgntn") ?? head.Get("NtfctnPgntn") ?? pages;
        var page = pages?.Required("PgNb");
        if (!ids.Add((id, page))) throw head.Fail("The same Id was used before in this file.");
        int? pageNumber = page is null ? null : int.TryParse(page, NumberStyles.None, null, out int number) ? number : throw head.Fail("PgNb is not a number.");
        // A balance or a total of one page can belong to the whole statement.
        bool complete = page is null || pageNumber == 1 && pages!.Value.Flag("LastPgInd");

        var balances = head.All("Bal").Select(node => (Node: node, Amount: node.Amount("Amt"))).ToList();
        IsoNode? early = null;
        string? currency = head.Text("Acct/Ccy") ?? balances.FirstOrDefault().Amount.Currency;
        if (currency is null && reader.Element == "Ntry") currency = (early = reader.Take()).Value.Amount("Amt").Currency;
        if (currency is null) throw head.Fail("The account has no currency.");
        if (Money.DecimalPlaces(currency) is null) throw head.Fail("The currency of the account is not known.");

        var statement = new StatementRow(tables, head.First("Acct/Id/IBAN", "Acct/Id/Othr/Id") ?? throw head.Fail("The account has no number."), currency)
        {
            ["StatementId"] = id,
            ["SequenceNumber"] = head.First("ElctrncSeqNb", "LglSeqNb"),
            ["Page"] = pageNumber,
            ["CopyIndicator"] = head.Text("CpyDplctInd"),
            ["AccountOwner"] = head.Text("Acct/Ownr/Nm"),
            ["Bank"] = head.First("Acct/Svcr/FinInstnId/BICFI", "Acct/Svcr/FinInstnId/BIC"),
            ["FromDate"] = head.Date("FrToDt/FrDtTm"),
            ["ToDate"] = head.Date("FrToDt/ToDtTm")
        };

        var found = new Dictionary<string, decimal>();
        foreach (var (node, amount) in balances)
        {
            if (amount.Currency != currency) throw head.Fail("A balance has another currency than the account.");
            var code = node.First("Tp/CdOrPrtry/Cd", "Tp/CdOrPrtry/Prtry") ?? throw head.Fail("A balance has no type.");
            var signed = amount.Value * node.Sign("CdtDbtInd");
            if (!found.TryAdd(code, signed) && code is "OPBD" or "PRCD" or "CLBD" && found[code] != signed) throw head.Fail($"There are different balances of the type {code}.");
            statement.Balance(code switch
            {
                "OPBD" => "Opening",
                "PRCD" => "PreviousClosing",
                "CLBD" => "Closing",
                "ITBD" => "Interim",
                "OPAV" => "OpeningAvailable",
                "CLAV" => "ClosingAvailable",
                "ITAV" => "InterimAvailable",
                "FWAV" => "ForwardAvailable",
                "XPCD" => "Expected",
                _ => "Other"
            }, code, node.Date("Dt"), signed);
        }
        decimal? opening = found.TryGetValue("OPBD", out var first) ? first : found.TryGetValue("PRCD", out first) ? first : null;
        decimal? closing = found.TryGetValue("CLBD", out var last) ? last : null;
        statement["OpeningBalance"] = opening;
        statement["ClosingBalance"] = closing;

        int entries = 0, credits = 0;
        decimal creditSum = 0, debitSum = 0;
        while (early is not null || reader.Element == "Ntry")
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = early ?? reader.Take();
            early = null;
            var amount = ReadEntry(entry, statement);
            entries++;
            if (amount.Sign > 0) (credits, creditSum) = (credits + 1, creditSum + amount.Value); else debitSum += amount.Value;
        }
        while (reader.Element is { } name)
        {
            var node = reader.Take();
            if (name is "AddtlStmtInf" or "AddtlRptInf" or "AddtlNtfctnInf") statement["Information"] = node.Value;
            else if (name != "SplmtryData") throw BankFile.Fail(reader.Format, node.Line, "An element is not at its place after the entries.");
        }
        reader.Leave();
        statement.Complete();

        if (!complete) return;
        if (opening + statement.Booked != closing && opening is not null && closing is not null)
            throw head.Fail("The opening balance and the booked entries do not add up to the closing balance.");
        Check(head, "TxsSummry/TtlNtries", entries, creditSum + debitSum);
        Check(head, "TxsSummry/TtlCdtNtries", credits, creditSum);
        Check(head, "TxsSummry/TtlDbtNtries", entries - credits, debitSum);
    }

    private static void Check(IsoNode head, string path, int count, decimal sum)
    {
        if (head.Get(path) is not { } total) return;
        if (total.Text("NbOfNtries") is { } entries && Money.Number(entries) != count) throw head.Fail($"{path}/NbOfNtries does not match the entries.");
        if (total.Text("Sum") is { } text && Money.Number(text) != sum) throw head.Fail($"{path}/Sum does not match the entries.");
    }

    private static (int Sign, decimal Value) ReadEntry(IsoNode entry, StatementRow statement)
    {
        var (value, currency) = entry.Amount("Amt");
        if (currency != statement.Currency) throw entry.Fail("The entry has another currency than the account.");
        int sign = entry.Sign("CdtDbtInd");
        // From version 8 on, the status has a code inside.
        var state = entry.Get("Sts") ?? throw entry.Fail("Sts is missing.");
        var status = (state.Element.HasElements ? state.Text("Cd") : state.Value) switch
        {
            "BOOK" => "Booked",
            "PDNG" => "Pending",
            "INFO" => "Information",
            "FUTR" => "Future",
            _ => throw entry.Fail("Sts is not a known status.")
        };
        var details = entry.All("NtryDtls").SelectMany(one => one.All("TxDtls")).ToList();
        var batches = entry.All("NtryDtls").SelectMany(one => one.All("Btch")).ToList();
        var payments = details.Select(Payment).ToList();
        (string, object?)[] own = payments.Count == 1 ? payments[0] : batches.Count == 1 ? [("BatchReference", batches[0].Text("PmtInfId"))] : [];
        // The reference of the entry itself is the one that MT940 carries too.
        var reference = entry.Text("AcctSvcrRef");
        var row = statement.Transaction(sign * value, status,
        [
            ("BookingDate", entry.Date("BookgDt")), ("ValueDate", entry.Date("ValDt")), ("IsReversal", entry.Flag("RvslInd")), ("EntryReference", entry.Text("NtryRef")),
            ("IsoTransactionCode", IsoCode(entry)), ("BankTransactionCode", entry.Text("BkTxCd/Prtry/Cd")), ("Description", entry.Text("AddtlNtryInf")),
            ("DetailCount", details.Count), .. own
        ]);
        if (reference is not null) row["BankReference"] = reference;
        for (int i = 0; i < details.Count; i++)
        {
            var path = details[i].Get("Amt") is not null ? "Amt" : details[i].Get("AmtDtls/TxAmt/Amt") is not null ? "AmtDtls/TxAmt/Amt" : null;
            (decimal Value, string Currency)? amount = path is null ? null : details[i].Amount(path);
            int direction = details[i].Get("CdtDbtInd") is null ? sign : details[i].Sign("CdtDbtInd");
            statement.Detail(i + 1, amount?.Value * direction, amount?.Currency, payments[i], details[i].Text("AddtlTxInf"));
        }
        return (sign, value);
    }

    private static string? IsoCode(IsoNode entry) => entry.Get("BkTxCd/Domn") is not { } code ? null
        : $"{code.Required("Cd")}-{code.Required("Fmly/Cd")}-{code.Required("Fmly/SubFmlyCd")}";

    private static (string, object?)[] Payment(IsoNode detail)
    {
        string? Party(string role) => detail.First($"RltdPties/{role}/Nm", $"RltdPties/{role}/Pty/Nm");
        string? Account(string role) => detail.First($"RltdPties/{role}Acct/Id/IBAN", $"RltdPties/{role}Acct/Id/Othr/Id");
        string? Bank(string role) => detail.First($"RltdAgts/{role}Agt/FinInstnId/BICFI", $"RltdAgts/{role}Agt/FinInstnId/BIC");
        string? Join(IEnumerable<string?> parts) => string.Join('\n', parts.Where(part => part is not null)) is { Length: > 0 } text ? text : null;
        var remittance = detail.Get("RmtInf");
        return
        [
            ("CustomerReference", detail.Text("Refs/EndToEndId") is var reference && reference == "NOTPROVIDED" ? null : reference),
            ("BankReference", detail.Text("Refs/AcctSvcrRef")), ("BatchReference", detail.Text("Refs/PmtInfId")),
            ("InstructionReference", detail.Text("Refs/InstrId")), ("MandateReference", detail.Text("Refs/MndtId")),
            ("DebtorName", Party("Dbtr")), ("DebtorAccount", Account("Dbtr")), ("DebtorBank", Bank("Dbtr")),
            ("CreditorName", Party("Cdtr")), ("CreditorAccount", Account("Cdtr")), ("CreditorBank", Bank("Cdtr")),
            ("Remittance", Join(remittance?.All("Ustrd").Select(one => one.Value) ?? [])),
            ("CreditorReference", Join(remittance?.All("Strd").Select(one => one.Text("CdtrRefInf/Ref")) ?? [])),
            ("ReturnReason", detail.First("RtrInf/Rsn/Cd", "RtrInf/Rsn/Prtry"))
        ];
    }
}

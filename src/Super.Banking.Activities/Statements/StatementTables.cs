using System.Data;

namespace Super.Banking.Activities;

/// <summary>Collects the statements of one file in tables that are the same for every format.</summary>
internal sealed class StatementTables
{
    // Fields of a payment. A transaction has them itself if the file has exactly one detail for it.
    private static readonly (string, Type)[] Payment =
    [
        ("CustomerReference", typeof(string)), ("BankReference", typeof(string)), ("BatchReference", typeof(string)), ("InstructionReference", typeof(string)),
        ("MandateReference", typeof(string)), ("DebtorName", typeof(string)), ("DebtorAccount", typeof(string)), ("DebtorBank", typeof(string)),
        ("CreditorName", typeof(string)), ("CreditorAccount", typeof(string)), ("CreditorBank", typeof(string)), ("Remittance", typeof(string)),
        ("CreditorReference", typeof(string)), ("ReturnReason", typeof(string))
    ];

    internal DataTable Statements { get; } = Table("Statements",
        ("Statement", typeof(int)), ("StatementId", typeof(string)), ("SequenceNumber", typeof(string)), ("Page", typeof(int)), ("CopyIndicator", typeof(string)), ("IsInterim", typeof(bool)),
        ("Account", typeof(string)), ("Currency", typeof(string)), ("AccountOwner", typeof(string)), ("Bank", typeof(string)), ("FromDate", typeof(DateTime)),
        ("ToDate", typeof(DateTime)), ("OpeningBalance", typeof(decimal)), ("ClosingBalance", typeof(decimal)), ("TransactionCount", typeof(int)),
        ("BookedCredits", typeof(decimal)), ("BookedDebits", typeof(decimal)), ("Information", typeof(string)));

    internal DataTable Transactions { get; } = Table("Transactions",
        [("Statement", typeof(int)), ("Transaction", typeof(int)), ("Account", typeof(string)), ("BookingDate", typeof(DateTime)), ("ValueDate", typeof(DateTime)),
        ("Amount", typeof(decimal)), ("Currency", typeof(string)), ("Status", typeof(string)), ("IsReversal", typeof(bool)), ("EntryReference", typeof(string)),
        ("IsoTransactionCode", typeof(string)), ("BankTransactionCode", typeof(string)), ("Description", typeof(string)), ("SupplementaryDetails", typeof(string)),
        ("DetailCount", typeof(int)), .. Payment]);

    internal DataTable Details { get; } = Table("Details",
        [("Statement", typeof(int)), ("Transaction", typeof(int)), ("Detail", typeof(int)), ("Amount", typeof(decimal)), ("Currency", typeof(string)),
        .. Payment, ("Description", typeof(string))]);

    internal DataTable Balances { get; } = Table("Balances",
        ("Statement", typeof(int)), ("Type", typeof(string)), ("Code", typeof(string)), ("Date", typeof(DateTime)), ("Amount", typeof(decimal)),
        ("Currency", typeof(string)), ("ItemCount", typeof(int)));

    private int _rows;

    private static DataTable Table(string name, params (string Name, Type Type)[] columns)
    {
        var table = new DataTable(name);
        foreach (var column in columns) table.Columns.Add(column.Name, column.Type);
        return table;
    }

    internal DataRow Add(DataTable table, params (string Column, object? Value)[] values)
    {
        if (++_rows > BankFile.MaxRows) throw new InvalidDataException($"The file has more than {BankFile.MaxRows} statements, transactions, details and balances.");
        var row = table.NewRow();
        foreach (var (column, value) in values) row[column] = value ?? DBNull.Value;
        table.Rows.Add(row);
        return row;
    }
}

/// <summary>One statement while it is read.</summary>
internal sealed class StatementRow
{
    private readonly StatementTables _tables;
    private readonly DataRow _row;
    private readonly int _number;
    private int _transactions;
    private decimal _credits, _debits;

    internal StatementRow(StatementTables tables, string account, string currency)
    {
        (_tables, Account, Currency) = (tables, account, currency);
        _number = tables.Statements.Rows.Count + 1;
        _row = tables.Add(tables.Statements, ("Statement", _number), ("Account", account), ("Currency", currency));
    }

    internal string Account { get; }
    internal string Currency { get; }
    /// <summary>Booked credits minus booked debits.</summary>
    internal decimal Booked => _credits - _debits;

    internal object? this[string column] { set => _row[column] = value ?? DBNull.Value; }

    internal void Balance(string type, string code, DateTime? date, decimal amount, int? items = null) =>
        _tables.Add(_tables.Balances, ("Statement", _number), ("Type", type), ("Code", code), ("Date", date), ("Amount", amount), ("Currency", Currency), ("ItemCount", items));

    internal DataRow Transaction(decimal? amount, string status, params (string, object?)[] values)
    {
        if (status == "Booked" && amount is { } booked)
        {
            if (booked < 0) _debits -= booked; else _credits += booked;
        }
        return _tables.Add(_tables.Transactions, [("Statement", _number), ("Transaction", ++_transactions), ("Account", Account), ("Amount", amount),
            ("Currency", Currency), ("Status", status), ("IsReversal", false), ("DetailCount", 0), .. values]);
    }

    internal void Detail(int number, decimal? amount, string? currency, (string, object?)[] payment, string? description) =>
        _tables.Add(_tables.Details, [("Statement", _number), ("Transaction", _transactions), ("Detail", number), ("Amount", amount), ("Currency", currency),
            .. payment, ("Description", description)]);

    internal void Complete()
    {
        this["TransactionCount"] = _transactions;
        this["BookedCredits"] = _credits;
        this["BookedDebits"] = _debits;
    }
}

using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Banking.Activities;

/// <summary>Reads a bank statement in camt.052, camt.053, camt.054, MT940 or BAI2 into tables that are the same for every format.</summary>
[DisplayName("Read Bank Statement")]
[Description("Reads a bank statement in camt.052, camt.053, camt.054, MT940 or BAI2 into tables that are the same for every format.")]
public sealed class ReadBankStatement : BankingActivity
{
    internal const string FilePathDescription = "File from the bank. Its content decides the format.";
    internal const string EncodingDescription = "Encoding of an MT940 or BAI2 file, such as iso-8859-1 or windows-1252. Empty reads UTF-8. XML files name their own encoding.";
    internal const string DefaultCurrencyDescription = "Currency of BAI2 accounts for which the file names none, such as USD. Empty makes a missing currency an error.";
    internal const string StatementsDescription = "One row for each statement, with the account, the balances and the totals of the booked transactions.";
    internal const string TransactionsDescription = "One row for each transaction. Amount is negative for money that leaves the account.";
    internal const string DetailsDescription = "One row for each payment inside a transaction. Only camt files have them.";
    internal const string BalancesDescription = "One row for each balance and each total that the bank sent.";
    internal const string FormatDescription = "Format of the file, for example camt.053.001.08, MT940 or BAI2.";

    /// <summary>Creates the activity with its registered name.</summary>
    public ReadBankStatement() => DisplayName = "Read Bank Statement";

    /// <summary>File from the bank. Its content decides the format.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Encoding of an MT940 or BAI2 file, such as iso-8859-1 or windows-1252. Empty reads UTF-8.</summary>
    [Description(EncodingDescription)]
    public InArgument<string> Encoding { get; set; } = new();

    /// <summary>Currency of BAI2 accounts for which the file names none, such as USD. Empty makes a missing currency an error.</summary>
    [Description(DefaultCurrencyDescription)]
    public InArgument<string> DefaultCurrency { get; set; } = new();

    /// <summary>One row for each statement, with the account, the balances and the totals of the booked transactions.</summary>
    [Description(StatementsDescription)]
    public OutArgument<DataTable> Statements { get; set; } = new();

    /// <summary>One row for each transaction. Amount is negative for money that leaves the account.</summary>
    [Description(TransactionsDescription)]
    public OutArgument<DataTable> Transactions { get; set; } = new();

    /// <summary>One row for each payment inside a transaction. Only camt files have them.</summary>
    [Description(DetailsDescription)]
    public OutArgument<DataTable> Details { get; set; } = new();

    /// <summary>One row for each balance and each total that the bank sent.</summary>
    [Description(BalancesDescription)]
    public OutArgument<DataTable> Balances { get; set; } = new();

    /// <summary>Format of the file, for example camt.053.001.08, MT940 or BAI2.</summary>
    [Description(FormatDescription)]
    public OutArgument<string> Format { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        var (encoding, currency) = (Input.Optional(Encoding, context), Input.Optional(DefaultCurrency, context));
        if (currency is not null && Money.DecimalPlaces(currency) is null)
            throw new ArgumentException("DefaultCurrency must be a known currency code such as USD.", nameof(DefaultCurrency));
        return cancellation =>
        {
            var (tables, format) = Read(path, encoding, currency, cancellation);
            return done =>
            {
                Statements.Set(done, tables.Statements);
                Transactions.Set(done, tables.Transactions);
                Details.Set(done, tables.Details);
                Balances.Set(done, tables.Balances);
                Format.Set(done, format);
            };
        };
    }

    internal static (StatementTables Tables, string Format) Read(string path, string? encoding, string? currency, CancellationToken cancellation)
    {
        var tables = new StatementTables();
        using var file = BankFile.Open(path);
        if (BankFile.IsXml(file)) return (tables, Camt.Read(file, tables, cancellation));
        var lines = BankFile.Lines(file, encoding, cancellation);
        if (Mt940.Matches(lines)) return (tables, Mt940.Read(lines, tables, cancellation));
        if (Bai2.Matches(lines)) return (tables, Bai2.Read(lines, currency, tables, cancellation));
        throw new InvalidDataException("The file does not start like a camt, MT940 or BAI2 file.");
    }
}

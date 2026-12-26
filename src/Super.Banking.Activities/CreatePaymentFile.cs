using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Banking.Activities;

/// <summary>Writes a pain.001 file with SEPA credit transfers. It checks every payment first and writes no file if one is wrong.</summary>
[DisplayName("Create Payment File")]
[Description("Writes a pain.001 file with SEPA credit transfers. It checks every payment first and writes no file if one is wrong.")]
public sealed class CreatePaymentFile : BankingActivity
{
    internal const string FilePathDescription = "File to write. The folder must exist. An existing file is an error, so a payment file is never replaced.";
    internal const string PaymentsDescription = "One row for each payment. Columns: Name, Iban, Amount and EndToEndId, and if needed Bic, Currency, Remittance, CreditorReference, Town and Country. Other columns are an error.";
    internal const string MessageIdDescription = "Your unique ID of this file, up to 35 characters. Use the same ID when you create the same file again, so that the bank can find duplicates.";
    internal const string DebtorNameDescription = "Name of the owner of the account that pays, up to 70 characters.";
    internal const string DebtorIbanDescription = "IBAN of the account that pays, without spaces.";
    internal const string DebtorBicDescription = "BIC of the bank that pays. Leave it empty if your bank does not need it.";
    internal const string DebtorTownDescription = "Town of the owner of the account. Set it together with Debtor country. A payment to or from a country outside the EEA needs both.";
    internal const string DebtorCountryDescription = "Two-letter country code of the owner of the account, such as DE.";
    internal const string ExecutionDateDescription = "Day on which the bank executes the payments. A day before today is an error.";
    internal const string ExpectedCountDescription = "Number of payments that you expect from another source. A different number is an error. Leave it empty to skip this check.";
    internal const string ExpectedTotalDescription = "Sum in euros that you expect from another source. A different sum is an error. Leave it empty to skip this check.";
    internal const string SingleBookingDescription = "Asks the bank to book each payment on its own on your account statement. Otherwise the agreement with the bank decides.";
    internal const string SchemaFileDescription = "XSD file of the message from your bank or from ISO 20022. If you set it, the file must match it before it is written.";
    internal const string VersionDescription = "Version of the pain.001 message. Ask your bank which one it accepts.";
    internal const string CountDescription = "Number of payments in the file.";
    internal const string TotalDescription = "Sum of all payments in euros.";

    /// <summary>Creates the activity with its registered name.</summary>
    public CreatePaymentFile() => DisplayName = "Create Payment File";

    /// <summary>File to write. The folder must exist. An existing file is an error, so a payment file is never replaced.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>One row for each payment. The columns have fixed names, and other columns are an error.</summary>
    [RequiredArgument, Description(PaymentsDescription)]
    public InArgument<DataTable> Payments { get; set; } = new();

    /// <summary>Your unique ID of this file, up to 35 characters.</summary>
    [RequiredArgument, Description(MessageIdDescription)]
    public InArgument<string> MessageId { get; set; } = new();

    /// <summary>Name of the owner of the account that pays, up to 70 characters.</summary>
    [RequiredArgument, Description(DebtorNameDescription)]
    public InArgument<string> DebtorName { get; set; } = new();

    /// <summary>IBAN of the account that pays, without spaces.</summary>
    [RequiredArgument, Description(DebtorIbanDescription)]
    public InArgument<string> DebtorIban { get; set; } = new();

    /// <summary>BIC of the bank that pays. Leave it empty if your bank does not need it.</summary>
    [Description(DebtorBicDescription)]
    public InArgument<string> DebtorBic { get; set; } = new();

    /// <summary>Town of the owner of the account. A payment to or from a country outside the EEA needs it.</summary>
    [Description(DebtorTownDescription)]
    public InArgument<string> DebtorTown { get; set; } = new();

    /// <summary>Two-letter country code of the owner of the account, such as DE.</summary>
    [Description(DebtorCountryDescription)]
    public InArgument<string> DebtorCountry { get; set; } = new();

    /// <summary>Day on which the bank executes the payments. A day before today is an error.</summary>
    [RequiredArgument, Description(ExecutionDateDescription)]
    public InArgument<DateTime> ExecutionDate { get; set; } = new();

    /// <summary>Number of payments that you expect from another source. A different number is an error.</summary>
    [Description(ExpectedCountDescription)]
    public InArgument<int?> ExpectedCount { get; set; } = new();

    /// <summary>Sum in euros that you expect from another source. A different sum is an error.</summary>
    [Description(ExpectedTotalDescription)]
    public InArgument<decimal?> ExpectedTotal { get; set; } = new();

    /// <summary>Asks the bank to book each payment on its own on your account statement.</summary>
    [Description(SingleBookingDescription)]
    public InArgument<bool> SingleBooking { get; set; } = new();

    /// <summary>XSD file of the message. If you set it, the file must match it before it is written.</summary>
    [Description(SchemaFileDescription)]
    public InArgument<string> SchemaFile { get; set; } = new();

    /// <summary>Version of the pain.001 message. Ask your bank which one it accepts.</summary>
    [Description(VersionDescription)]
    public PainVersion Version { get; set; }

    /// <summary>Number of payments in the file.</summary>
    [Description(CountDescription)]
    public OutArgument<int> Count { get; set; } = new();

    /// <summary>Sum of all payments in euros.</summary>
    [Description(TotalDescription)]
    public OutArgument<decimal> Total { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        var table = Payments.Get(context) ?? throw new ArgumentNullException(nameof(Payments));
        if (!Enum.IsDefined(Version)) throw new ArgumentOutOfRangeException(nameof(Version));
        var order = new PaymentOrder(MessageId.Get(context) ?? "", DebtorName.Get(context) ?? "", DebtorIban.Get(context) ?? "", Input.Optional(DebtorBic, context),
            Input.Optional(DebtorTown, context), Input.Optional(DebtorCountry, context), ExecutionDate.Get(context), SingleBooking.Get(context));
        var (count, total) = (ExpectedCount.Get(context), ExpectedTotal.Get(context));
        var (schema, version) = (Input.Optional(SchemaFile, context), Version);
        return cancellation =>
        {
            var payments = PaymentCheck.Read(order, version, table, count, total, DateTime.Today, cancellation);
            PaymentFile.Write(path, order, payments, version, schema, DateTime.UtcNow, cancellation);
            return done =>
            {
                Count.Set(done, payments.Count);
                Total.Set(done, payments.Sum(payment => payment.Amount));
            };
        };
    }
}

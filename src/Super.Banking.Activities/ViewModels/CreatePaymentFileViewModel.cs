using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Banking.Activities.ViewModels.PropertyDesign;

namespace Super.Banking.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CreatePaymentFile"/>.</summary>
public sealed class CreatePaymentFileViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CreatePaymentFileViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CreatePaymentFile.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.Payments"/>
    public DesignInArgument<DataTable> Payments { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.MessageId"/>
    public DesignInArgument<string> MessageId { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.DebtorName"/>
    public DesignInArgument<string> DebtorName { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.DebtorIban"/>
    public DesignInArgument<string> DebtorIban { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.DebtorBic"/>
    public DesignInArgument<string> DebtorBic { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.DebtorTown"/>
    public DesignInArgument<string> DebtorTown { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.DebtorCountry"/>
    public DesignInArgument<string> DebtorCountry { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.ExecutionDate"/>
    public DesignInArgument<DateTime> ExecutionDate { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.ExpectedCount"/>
    public DesignInArgument<int?> ExpectedCount { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.ExpectedTotal"/>
    public DesignInArgument<decimal?> ExpectedTotal { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.SingleBooking"/>
    public DesignInArgument<bool> SingleBooking { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.SchemaFile"/>
    public DesignInArgument<string> SchemaFile { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.Version"/>
    public DesignProperty<PainVersion> Version { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.Count"/>
    public DesignOutArgument<int> Count { get; set; } = new();

    /// <inheritdoc cref="CreatePaymentFile.Total"/>
    public DesignOutArgument<decimal> Total { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", CreatePaymentFile.FilePathDescription, required: true);
        Configure(Payments, 1, "Payments", CreatePaymentFile.PaymentsDescription, required: true);
        Configure(MessageId, 2, "Message ID", CreatePaymentFile.MessageIdDescription, required: true);
        Configure(DebtorName, 3, "Debtor name", CreatePaymentFile.DebtorNameDescription, required: true);
        Configure(DebtorIban, 4, "Debtor IBAN", CreatePaymentFile.DebtorIbanDescription, required: true);
        Configure(DebtorBic, 5, "Debtor BIC", CreatePaymentFile.DebtorBicDescription);
        Configure(DebtorTown, 6, "Debtor town", CreatePaymentFile.DebtorTownDescription);
        Configure(DebtorCountry, 7, "Debtor country", CreatePaymentFile.DebtorCountryDescription);
        Configure(ExecutionDate, 8, "Execution date", CreatePaymentFile.ExecutionDateDescription, required: true);
        Configure(ExpectedCount, 9, "Expected count", CreatePaymentFile.ExpectedCountDescription);
        Configure(ExpectedTotal, 10, "Expected total", CreatePaymentFile.ExpectedTotalDescription);
        Configure(SingleBooking, 11, "Single booking", CreatePaymentFile.SingleBookingDescription);
        Configure(SchemaFile, 12, "Schema file", CreatePaymentFile.SchemaFileDescription);
        Configure(Version, 13, "Message version", CreatePaymentFile.VersionDescription);
        Choose(Version);
        Configure(Count, 14, "Count", CreatePaymentFile.CountDescription);
        Configure(Total, 15, "Total", CreatePaymentFile.TotalDescription);
    }
}

using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Banking.Activities.ViewModels.PropertyDesign;

namespace Super.Banking.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadBankStatement"/>.</summary>
public sealed class ReadBankStatementViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadBankStatementViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadBankStatement.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ReadBankStatement.Encoding"/>
    public DesignInArgument<string> Encoding { get; set; } = new();

    /// <inheritdoc cref="ReadBankStatement.DefaultCurrency"/>
    public DesignInArgument<string> DefaultCurrency { get; set; } = new();

    /// <inheritdoc cref="ReadBankStatement.Statements"/>
    public DesignOutArgument<DataTable> Statements { get; set; } = new();

    /// <inheritdoc cref="ReadBankStatement.Transactions"/>
    public DesignOutArgument<DataTable> Transactions { get; set; } = new();

    /// <inheritdoc cref="ReadBankStatement.Details"/>
    public DesignOutArgument<DataTable> Details { get; set; } = new();

    /// <inheritdoc cref="ReadBankStatement.Balances"/>
    public DesignOutArgument<DataTable> Balances { get; set; } = new();

    /// <inheritdoc cref="ReadBankStatement.Format"/>
    public DesignOutArgument<string> Format { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", ReadBankStatement.FilePathDescription, required: true);
        Configure(Encoding, 1, "Encoding", ReadBankStatement.EncodingDescription);
        Configure(DefaultCurrency, 2, "Default currency", ReadBankStatement.DefaultCurrencyDescription);
        Configure(Statements, 3, "Statements", ReadBankStatement.StatementsDescription);
        Configure(Transactions, 4, "Transactions", ReadBankStatement.TransactionsDescription, principal: true);
        Configure(Details, 5, "Details", ReadBankStatement.DetailsDescription);
        Configure(Balances, 6, "Balances", ReadBankStatement.BalancesDescription);
        Configure(Format, 7, "Format", ReadBankStatement.FormatDescription);
    }
}

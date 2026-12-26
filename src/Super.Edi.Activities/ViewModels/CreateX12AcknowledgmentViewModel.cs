using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Edi.Activities.ViewModels.PropertyDesign;

namespace Super.Edi.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CreateX12Acknowledgment"/>.</summary>
public sealed class CreateX12AcknowledgmentViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CreateX12AcknowledgmentViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CreateX12Acknowledgment.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.Type"/>
    public DesignProperty<X12AcknowledgmentType> Type { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.ControlNumber"/>
    public DesignInArgument<string> ControlNumber { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.RejectedReferences"/>
    public DesignInArgument<IEnumerable<string>> RejectedReferences { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.Version"/>
    public DesignInArgument<string> Version { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.Timestamp"/>
    public DesignInArgument<DateTime> Timestamp { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.OutputPath"/>
    public DesignInArgument<string> OutputPath { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.Encoding"/>
    public DesignInArgument<string> Encoding { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.Acknowledgment"/>
    public DesignOutArgument<string> Acknowledgment { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.IsAccepted"/>
    public DesignOutArgument<bool> IsAccepted { get; set; } = new();

    /// <inheritdoc cref="CreateX12Acknowledgment.Issues"/>
    public DesignOutArgument<DataTable> Issues { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", Input.FilePathDescription, principal: true);
        Configure(Text, 1, "Text", Input.TextDescription);
        Configure(Type, 2, "Type", CreateX12Acknowledgment.TypeDescription, principal: true);
        Configure(ControlNumber, 3, "Control number", Input.ControlNumberDescription, required: true);
        Configure(RejectedReferences, 4, "Rejected references", CreateX12Acknowledgment.RejectedReferencesDescription);
        Configure(Version, 5, "Version", CreateX12Acknowledgment.VersionDescription);
        Configure(Timestamp, 6, "Timestamp", Input.TimestampDescription);
        Configure(OutputPath, 7, "Output path", Input.OutputPathDescription);
        Configure(Encoding, 8, "Encoding", Input.EncodingDescription);
        Configure(Acknowledgment, 9, "Acknowledgment", CreateX12Acknowledgment.AcknowledgmentDescription, principal: true);
        Configure(IsAccepted, 10, "Is accepted", CreateX12Acknowledgment.IsAcceptedDescription);
        Configure(Issues, 11, "Issues", Input.IssuesDescription);
        Choose(Type);
    }
}

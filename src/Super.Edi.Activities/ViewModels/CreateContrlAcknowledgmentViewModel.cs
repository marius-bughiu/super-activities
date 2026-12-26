using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Edi.Activities.ViewModels.PropertyDesign;

namespace Super.Edi.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CreateContrlAcknowledgment"/>.</summary>
public sealed class CreateContrlAcknowledgmentViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CreateContrlAcknowledgmentViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CreateContrlAcknowledgment.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.ControlNumber"/>
    public DesignInArgument<string> ControlNumber { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.RejectedReferences"/>
    public DesignInArgument<IEnumerable<string>> RejectedReferences { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.Version"/>
    public DesignInArgument<string> Version { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.Timestamp"/>
    public DesignInArgument<DateTime> Timestamp { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.OutputPath"/>
    public DesignInArgument<string> OutputPath { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.Encoding"/>
    public DesignInArgument<string> Encoding { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.Acknowledgment"/>
    public DesignOutArgument<string> Acknowledgment { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.IsAccepted"/>
    public DesignOutArgument<bool> IsAccepted { get; set; } = new();

    /// <inheritdoc cref="CreateContrlAcknowledgment.Issues"/>
    public DesignOutArgument<DataTable> Issues { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", Input.FilePathDescription, principal: true);
        Configure(Text, 1, "Text", Input.TextDescription);
        Configure(ControlNumber, 2, "Control number", Input.ControlNumberDescription, required: true);
        Configure(RejectedReferences, 3, "Rejected references", CreateContrlAcknowledgment.RejectedReferencesDescription);
        Configure(Version, 4, "Version", CreateContrlAcknowledgment.VersionDescription);
        Configure(Timestamp, 5, "Timestamp", Input.TimestampDescription);
        Configure(OutputPath, 6, "Output path", Input.OutputPathDescription);
        Configure(Encoding, 7, "Encoding", Input.EncodingDescription);
        Configure(Acknowledgment, 8, "Acknowledgment", CreateContrlAcknowledgment.AcknowledgmentDescription, principal: true);
        Configure(IsAccepted, 9, "Is accepted", CreateContrlAcknowledgment.IsAcceptedDescription);
        Configure(Issues, 10, "Issues", Input.IssuesDescription);
    }
}

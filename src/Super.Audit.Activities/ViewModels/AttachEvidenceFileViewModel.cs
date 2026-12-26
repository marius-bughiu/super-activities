using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Audit.Activities.ViewModels;

/// <summary>Studio designer for <see cref="AttachEvidenceFile"/>.</summary>
public sealed class AttachEvidenceFileViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public AttachEvidenceFileViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="AttachEvidenceFile.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="AttachEvidenceFile.Label"/>
    public DesignInArgument<string> Label { get; set; } = new();

    /// <inheritdoc cref="AttachEvidenceFile.ControlId"/>
    public DesignInArgument<string> ControlId { get; set; } = new();

    /// <inheritdoc cref="AttachEvidenceFile.ContentType"/>
    public DesignInArgument<string> ContentType { get; set; } = new();

    /// <inheritdoc cref="AttachEvidenceFile.RequireRecord"/>
    public DesignProperty<bool> RequireRecord { get; set; } = new();

    /// <inheritdoc cref="AttachEvidenceFile.Attached"/>
    public DesignOutArgument<bool> Attached { get; set; } = new();

    /// <inheritdoc cref="AttachEvidenceFile.Sha256"/>
    public DesignOutArgument<string> Sha256 { get; set; } = new();

    /// <summary>Shows what identifies the evidence on the activity card and the rest in the property panel.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        int order = 0;
        void Configure(DesignProperty property, string label, string description, bool principal = false)
        {
            property.OrderIndex = order++;
            property.DisplayName = label;
            property.Tooltip = description;
            property.IsPrincipal = principal;
        }

        Configure(FilePath, "File path", AttachEvidenceFile.FilePathDescription, principal: true);
        FilePath.IsRequired = true;
        Configure(Label, "Label", AttachEvidenceFile.LabelDescription, principal: true);
        Label.IsRequired = true;
        Configure(ControlId, "Control ID", SealEvidence.ControlIdDescription, principal: true);
        Configure(ContentType, "Content type", AttachEvidenceFile.ContentTypeDescription);
        Configure(RequireRecord, "Require record", AttachEvidenceFile.RequireRecordDescription);
        RequireRecord.Widget = new DefaultWidget { Type = ViewModelWidgetType.Toggle };
        Configure(Attached, "Attached", AttachEvidenceFile.AttachedDescription);
        Configure(Sha256, "SHA-256", AttachEvidenceFile.Sha256Description);
    }
}

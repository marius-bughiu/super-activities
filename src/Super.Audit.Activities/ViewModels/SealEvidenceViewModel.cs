using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;

namespace Super.Audit.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SealEvidence"/>.</summary>
public sealed class SealEvidenceViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SealEvidenceViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SealEvidence.Label"/>
    public DesignInArgument<string> Label { get; set; } = new();

    /// <inheritdoc cref="SealEvidence.ControlId"/>
    public DesignInArgument<string> ControlId { get; set; } = new();

    /// <inheritdoc cref="SealEvidence.Inputs"/>
    public DesignProperty<Dictionary<string, InArgument>> Inputs { get; set; } = new();

    /// <inheritdoc cref="SealEvidence.Outputs"/>
    public DesignProperty<Dictionary<string, InArgument>> Outputs { get; set; } = new();

    /// <inheritdoc cref="SealEvidence.RequireRecord"/>
    public DesignProperty<bool> RequireRecord { get; set; } = new();

    /// <inheritdoc cref="SealEvidence.Sealed"/>
    public DesignOutArgument<bool> Sealed { get; set; } = new();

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

        void Rows(DesignProperty<Dictionary<string, InArgument>> property) => property.Widget = new DefaultWidget
        {
            Type = ViewModelWidgetType.Dictionary,
            Metadata = new()
            {
                [WidgetMetadataConstants.DictionaryCt.WindowTitle] = property.DisplayName,
                [WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle] = "Name",
                [WidgetMetadataConstants.DictionaryCt.ColumnValueTitle] = "Value"
            }
        };

        Configure(Label, "Label", SealEvidence.LabelDescription, principal: true);
        Label.IsRequired = true;
        Configure(ControlId, "Control ID", SealEvidence.ControlIdDescription, principal: true);
        Configure(Inputs, "Inputs", SealEvidence.InputsDescription, principal: true);
        Rows(Inputs);
        Configure(Outputs, "Outputs", SealEvidence.OutputsDescription, principal: true);
        Rows(Outputs);
        Configure(RequireRecord, "Require record", SealEvidence.RequireRecordDescription);
        RequireRecord.Widget = new DefaultWidget { Type = ViewModelWidgetType.Toggle };
        Configure(Sealed, "Sealed", SealEvidence.SealedDescription);
    }
}

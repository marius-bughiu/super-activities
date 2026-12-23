using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Audit.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetJobProvenance"/>.</summary>
public sealed class GetJobProvenanceViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetJobProvenanceViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetJobProvenance.ExpectedSbom"/>
    public DesignInArgument<string> ExpectedSbom { get; set; } = new();

    /// <inheritdoc cref="GetJobProvenance.Record"/>
    public DesignOutArgument<string> Record { get; set; } = new();

    /// <summary>Shows the comparison input and snapshot output on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        ExpectedSbom.DisplayName = "Expected SBOM";
        ExpectedSbom.Tooltip = GetJobProvenance.ExpectedSbomDescription;
        ExpectedSbom.OrderIndex = 0;
        ExpectedSbom.IsPrincipal = true;
        Record.DisplayName = "Record";
        Record.Tooltip = GetJobProvenance.RecordDescription;
        Record.OrderIndex = 1;
        Record.IsPrincipal = true;
    }
}

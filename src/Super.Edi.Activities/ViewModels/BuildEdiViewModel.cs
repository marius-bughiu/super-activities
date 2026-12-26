using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Edi.Activities.ViewModels.PropertyDesign;

namespace Super.Edi.Activities.ViewModels;

/// <summary>Studio designer for <see cref="BuildEdiActivity"/>.</summary>
public abstract class BuildEdiViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    private protected BuildEdiViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="BuildEdiActivity.Json"/>
    public DesignInArgument<string> Json { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.Tables"/>
    public DesignInArgument<DataSet> Tables { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.Map"/>
    public DesignInArgument<string> Map { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.Header"/>
    public DesignInArgument<string> Header { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.ControlNumber"/>
    public DesignInArgument<string> ControlNumber { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.Timestamp"/>
    public DesignInArgument<DateTime> Timestamp { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.OutputPath"/>
    public DesignInArgument<string> OutputPath { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.Encoding"/>
    public DesignInArgument<string> Encoding { get; set; } = new();

    /// <inheritdoc cref="BuildEdiActivity.Output"/>
    public DesignOutArgument<string> Output { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(Json, 0, "JSON", BuildEdiActivity.JsonDescription, principal: true);
        Configure(Tables, 1, "Tables", BuildEdiActivity.TablesDescription);
        Configure(Map, 2, "Map", Input.MapDescription);
        Configure(Header, 3, "Header", BuildEdiActivity.HeaderDescription, principal: true);
        Configure(ControlNumber, 4, "Control number", Input.ControlNumberDescription);
        Configure(Timestamp, 5, "Timestamp", Input.TimestampDescription);
        Configure(OutputPath, 6, "Output path", Input.OutputPathDescription);
        Configure(Encoding, 7, "Encoding", Input.EncodingDescription);
        Configure(Output, 8, "Output", BuildEdiActivity.OutputDescription, principal: true);
    }
}

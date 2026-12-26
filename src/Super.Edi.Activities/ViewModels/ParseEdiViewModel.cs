using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Edi.Activities.ViewModels.PropertyDesign;

namespace Super.Edi.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ParseEdiActivity"/>.</summary>
public abstract class ParseEdiViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    private protected ParseEdiViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ParseEdiActivity.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ParseEdiActivity.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="ParseEdiActivity.Encoding"/>
    public DesignInArgument<string> Encoding { get; set; } = new();

    /// <inheritdoc cref="ParseEdiActivity.Map"/>
    public DesignInArgument<string> Map { get; set; } = new();

    /// <inheritdoc cref="ParseEdiActivity.FailOnIssues"/>
    public DesignInArgument<bool> FailOnIssues { get; set; } = new();

    /// <inheritdoc cref="ParseEdiActivity.Json"/>
    public DesignOutArgument<string> Json { get; set; } = new();

    /// <inheritdoc cref="ParseEdiActivity.Tables"/>
    public DesignOutArgument<DataSet> Tables { get; set; } = new();

    /// <inheritdoc cref="ParseEdiActivity.Issues"/>
    public DesignOutArgument<DataTable> Issues { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", Input.FilePathDescription, principal: true);
        Configure(Text, 1, "Text", Input.TextDescription);
        Configure(Encoding, 2, "Encoding", Input.EncodingDescription);
        Configure(Map, 3, "Map", Input.MapDescription, principal: true);
        Configure(FailOnIssues, 4, "Fail on issues", Input.FailOnIssuesDescription);
        Configure(Json, 5, "JSON", ParseEdiActivity.JsonDescription, principal: true);
        Configure(Tables, 6, "Tables", ParseEdiActivity.TablesDescription);
        Configure(Issues, 7, "Issues", Input.IssuesDescription);
    }
}

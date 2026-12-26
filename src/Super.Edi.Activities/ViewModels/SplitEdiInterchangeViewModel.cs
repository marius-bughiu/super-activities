using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Edi.Activities.ViewModels.PropertyDesign;

namespace Super.Edi.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SplitEdiInterchange"/>.</summary>
public sealed class SplitEdiInterchangeViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SplitEdiInterchangeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SplitEdiInterchange.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.Encoding"/>
    public DesignInArgument<string> Encoding { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.SplitBy"/>
    public DesignProperty<EdiSplitLevel> SplitBy { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.OutputFolder"/>
    public DesignInArgument<string> OutputFolder { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.FailOnIssues"/>
    public DesignInArgument<bool> FailOnIssues { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.Interchanges"/>
    public DesignOutArgument<string[]> Interchanges { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.Files"/>
    public DesignOutArgument<string[]> Files { get; set; } = new();

    /// <inheritdoc cref="SplitEdiInterchange.Issues"/>
    public DesignOutArgument<DataTable> Issues { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", Input.FilePathDescription, principal: true);
        Configure(Text, 1, "Text", Input.TextDescription);
        Configure(Encoding, 2, "Encoding", Input.EncodingDescription);
        Configure(SplitBy, 3, "Split by", SplitEdiInterchange.SplitByDescription, principal: true);
        Configure(OutputFolder, 4, "Output folder", SplitEdiInterchange.OutputFolderDescription, principal: true);
        Configure(FailOnIssues, 5, "Fail on issues", Input.FailOnIssuesDescription);
        Configure(Interchanges, 6, "Interchanges", SplitEdiInterchange.InterchangesDescription);
        Configure(Files, 7, "Files", SplitEdiInterchange.FilesDescription, principal: true);
        Configure(Issues, 8, "Issues", Input.IssuesDescription);
        Choose(SplitBy);
    }
}

using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Collections;
using static Super.Json.Activities.ViewModels.PropertyDesign;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="WriteJsonLines"/>.</summary>
public sealed class WriteJsonLinesViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public WriteJsonLinesViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="WriteJsonLines.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="WriteJsonLines.Records"/>
    public DesignInArgument<IEnumerable> Records { get; set; } = new();

    /// <inheritdoc cref="WriteJsonLines.Append"/>
    public DesignInArgument<bool> Append { get; set; } = new();

    /// <inheritdoc cref="WriteJsonLines.RecordCount"/>
    public DesignOutArgument<long> RecordCount { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";
        ConfigureRequired(FilePath, 0, "File path", WriteJsonLines.FilePathDescription);
        ConfigureRequired(Records, 1, "Records", WriteJsonLines.RecordsDescription);
        Configure(Append, 2, "Append", WriteJsonLines.AppendDescription);
        Configure(RecordCount, 3, "Record count", WriteJsonLines.RecordCountDescription);
    }
}

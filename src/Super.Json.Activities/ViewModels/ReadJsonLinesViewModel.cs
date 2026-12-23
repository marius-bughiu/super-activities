using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using Newtonsoft.Json.Linq;
using static Super.Json.Activities.ViewModels.PropertyDesign;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadJsonLines"/>.</summary>
public sealed class ReadJsonLinesViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadJsonLinesViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadJsonLines.Body"/>
    public DesignProperty<ActivityAction<JToken[]>> Body { get; set; } = new();

    /// <inheritdoc cref="ReadJsonLines.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ReadJsonLines.BatchSize"/>
    public DesignInArgument<int> BatchSize { get; set; } = new();

    /// <inheritdoc cref="ReadJsonLines.RecordCount"/>
    public DesignOutArgument<long> RecordCount { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this scope in the workflow.";
        ConfigureRequired(Body, 0, "Body", ReadJsonLines.BodyDescription);
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        ConfigureRequired(FilePath, 1, "File path", ReadJsonLines.FilePathDescription);
        Configure(BatchSize, 2, "Batch size", ReadJsonLines.BatchSizeDescription);
        Configure(RecordCount, 3, "Record count", ReadJsonLines.RecordCountDescription);
    }
}

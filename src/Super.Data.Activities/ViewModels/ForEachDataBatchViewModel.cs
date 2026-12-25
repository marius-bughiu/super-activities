using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ForEachDataBatch"/>.</summary>
public sealed class ForEachDataBatchViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ForEachDataBatchViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ForEachDataBatch.Body"/>
    public DesignProperty<ActivityAction<DataTable>> Body { get; set; } = new();

    /// <inheritdoc cref="ForEachDataBatch.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ForEachDataBatch.BatchSize"/>
    public DesignInArgument<int> BatchSize { get; set; } = new();

    /// <inheritdoc cref="ForEachDataBatch.Columns"/>
    public DesignInArgument<IEnumerable<string>> Columns { get; set; } = new();

    /// <inheritdoc cref="ForEachDataBatch.TextColumns"/>
    public DesignInArgument<IEnumerable<string>> TextColumns { get; set; } = new();

    /// <inheritdoc cref="ForEachDataBatch.RowCount"/>
    public DesignOutArgument<long> RowCount { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(Body, 0, "Body", ForEachDataBatch.BodyDescription, required: true);
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        Configure(FilePath, 1, "File path", ForEachDataBatch.FilePathDescription, required: true);
        Configure(BatchSize, 2, "Batch size", ForEachDataBatch.BatchSizeDescription);
        Configure(Columns, 3, "Columns", Input.ColumnsDescription);
        Configure(TextColumns, 4, "Text columns", Input.TextColumnsDescription);
        Configure(RowCount, 5, "Row count", ForEachDataBatch.RowCountDescription);
    }
}

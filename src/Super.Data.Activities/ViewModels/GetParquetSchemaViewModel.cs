using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetParquetSchema"/>.</summary>
public sealed class GetParquetSchemaViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetParquetSchemaViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetParquetSchema.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="GetParquetSchema.Columns"/>
    public DesignOutArgument<DataTable> Columns { get; set; } = new();

    /// <inheritdoc cref="GetParquetSchema.RowCount"/>
    public DesignOutArgument<long> RowCount { get; set; } = new();

    /// <inheritdoc cref="GetParquetSchema.RowGroupCount"/>
    public DesignOutArgument<int> RowGroupCount { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", GetParquetSchema.FilePathDescription, required: true);
        Configure(Columns, 1, "Columns", GetParquetSchema.ColumnsDescription, principal: true);
        Configure(RowCount, 2, "Row count", GetParquetSchema.RowCountDescription);
        Configure(RowGroupCount, 3, "Row group count", GetParquetSchema.RowGroupCountDescription);
    }
}

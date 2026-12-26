using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadParquet"/>.</summary>
public sealed class ReadParquetViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadParquetViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadParquet.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ReadParquet.Columns"/>
    public DesignInArgument<IEnumerable<string>> Columns { get; set; } = new();

    /// <inheritdoc cref="ReadParquet.TextColumns"/>
    public DesignInArgument<IEnumerable<string>> TextColumns { get; set; } = new();

    /// <inheritdoc cref="ReadParquet.MaxRows"/>
    public DesignInArgument<int> MaxRows { get; set; } = new();

    /// <inheritdoc cref="ReadParquet.Table"/>
    public DesignOutArgument<DataTable> Table { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", ReadParquet.FilePathDescription, required: true);
        Configure(Columns, 1, "Columns", Input.ColumnsDescription);
        Configure(TextColumns, 2, "Text columns", Input.TextColumnsDescription);
        Configure(MaxRows, 3, "Maximum rows", Input.MaxRowsDescription);
        Configure(Table, 4, "Table", ReadParquet.TableDescription, principal: true);
    }
}

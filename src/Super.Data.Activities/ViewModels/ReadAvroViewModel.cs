using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadAvro"/>.</summary>
public sealed class ReadAvroViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadAvroViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadAvro.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="ReadAvro.Columns"/>
    public DesignInArgument<IEnumerable<string>> Columns { get; set; } = new();

    /// <inheritdoc cref="ReadAvro.TextColumns"/>
    public DesignInArgument<IEnumerable<string>> TextColumns { get; set; } = new();

    /// <inheritdoc cref="ReadAvro.MaxRows"/>
    public DesignInArgument<int> MaxRows { get; set; } = new();

    /// <inheritdoc cref="ReadAvro.Table"/>
    public DesignOutArgument<DataTable> Table { get; set; } = new();

    /// <inheritdoc cref="ReadAvro.Schema"/>
    public DesignOutArgument<string> Schema { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", ReadAvro.FilePathDescription, required: true);
        Configure(Columns, 1, "Columns", Input.ColumnsDescription);
        Configure(TextColumns, 2, "Text columns", Input.TextColumnsDescription);
        Configure(MaxRows, 3, "Maximum rows", Input.MaxRowsDescription);
        Configure(Table, 4, "Table", ReadAvro.TableDescription, principal: true);
        Configure(Schema, 5, "Schema", ReadAvro.SchemaDescription);
    }
}

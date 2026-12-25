using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="WriteAvro"/>.</summary>
public sealed class WriteAvroViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public WriteAvroViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="WriteAvro.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="WriteAvro.Table"/>
    public DesignInArgument<DataTable> Table { get; set; } = new();

    /// <inheritdoc cref="WriteAvro.Schema"/>
    public DesignInArgument<string> Schema { get; set; } = new();

    /// <inheritdoc cref="WriteAvro.SchemaFile"/>
    public DesignInArgument<string> SchemaFile { get; set; } = new();

    /// <inheritdoc cref="WriteAvro.ColumnTypes"/>
    public DesignInArgument<Dictionary<string, string>> ColumnTypes { get; set; } = new();

    /// <inheritdoc cref="WriteAvro.Compression"/>
    public DesignProperty<AvroCompression> Compression { get; set; } = new();

    /// <inheritdoc cref="WriteAvro.RowCount"/>
    public DesignOutArgument<long> RowCount { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", WriteAvro.FilePathDescription, required: true);
        Configure(Table, 1, "Table", WriteAvro.TableDescription, required: true);
        Configure(Schema, 2, "Schema", WriteAvro.SchemaDescription);
        Configure(SchemaFile, 3, "Schema file", WriteAvro.SchemaFileDescription);
        Configure(ColumnTypes, 4, "Column types", WriteAvro.ColumnTypesDescription);
        Configure(Compression, 5, "Compression", WriteAvro.CompressionDescription);
        Choose(Compression);
        Configure(RowCount, 6, "Row count", WriteAvro.RowCountDescription);
    }
}

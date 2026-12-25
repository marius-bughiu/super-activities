using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="WriteParquet"/>.</summary>
public sealed class WriteParquetViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public WriteParquetViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="WriteParquet.FilePath"/>
    public DesignInArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="WriteParquet.Table"/>
    public DesignInArgument<DataTable> Table { get; set; } = new();

    /// <inheritdoc cref="WriteParquet.ColumnTypes"/>
    public DesignInArgument<Dictionary<string, string>> ColumnTypes { get; set; } = new();

    /// <inheritdoc cref="WriteParquet.Compression"/>
    public DesignProperty<ParquetCompression> Compression { get; set; } = new();

    /// <inheritdoc cref="WriteParquet.RowGroupSize"/>
    public DesignInArgument<int> RowGroupSize { get; set; } = new();

    /// <inheritdoc cref="WriteParquet.RowCount"/>
    public DesignOutArgument<long> RowCount { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(FilePath, 0, "File path", WriteParquet.FilePathDescription, required: true);
        Configure(Table, 1, "Table", WriteParquet.TableDescription, required: true);
        Configure(ColumnTypes, 2, "Column types", Input.ColumnTypesDescription);
        Configure(Compression, 3, "Compression", WriteParquet.CompressionDescription);
        Choose(Compression);
        Configure(RowGroupSize, 4, "Row group size", WriteParquet.RowGroupSizeDescription);
        Configure(RowCount, 5, "Row count", WriteParquet.RowCountDescription);
    }
}

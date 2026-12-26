using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ConvertParquetToCsv"/>.</summary>
public sealed class ConvertParquetToCsvViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ConvertParquetToCsvViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ConvertParquetToCsv.SourceFile"/>
    public DesignInArgument<string> SourceFile { get; set; } = new();

    /// <inheritdoc cref="ConvertParquetToCsv.TargetFile"/>
    public DesignInArgument<string> TargetFile { get; set; } = new();

    /// <inheritdoc cref="ConvertParquetToCsv.Columns"/>
    public DesignInArgument<IEnumerable<string>> Columns { get; set; } = new();

    /// <inheritdoc cref="ConvertParquetToCsv.Delimiter"/>
    public DesignInArgument<string> Delimiter { get; set; } = new();

    /// <inheritdoc cref="ConvertParquetToCsv.HasHeader"/>
    public DesignInArgument<bool> HasHeader { get; set; } = new();

    /// <inheritdoc cref="ConvertParquetToCsv.RowCount"/>
    public DesignOutArgument<long> RowCount { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(SourceFile, 0, "Source file", ConvertParquetToCsv.SourceFileDescription, required: true);
        Configure(TargetFile, 1, "Target file", ConvertParquetToCsv.TargetFileDescription, required: true);
        Configure(Columns, 2, "Columns", Input.ColumnsDescription);
        Configure(Delimiter, 3, "Delimiter", Input.DelimiterDescription);
        Configure(HasHeader, 4, "Has header", ConvertParquetToCsv.HasHeaderDescription);
        Configure(RowCount, 5, "Row count", ConvertParquetToCsv.RowCountDescription);
    }
}

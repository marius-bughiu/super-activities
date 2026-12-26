using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Data.Activities.ViewModels.PropertyDesign;

namespace Super.Data.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ConvertCsvToParquet"/>.</summary>
public sealed class ConvertCsvToParquetViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ConvertCsvToParquetViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ConvertCsvToParquet.SourceFile"/>
    public DesignInArgument<string> SourceFile { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.TargetFile"/>
    public DesignInArgument<string> TargetFile { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.ColumnTypes"/>
    public DesignInArgument<Dictionary<string, string>> ColumnTypes { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.Delimiter"/>
    public DesignInArgument<string> Delimiter { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.HasHeader"/>
    public DesignInArgument<bool> HasHeader { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.Culture"/>
    public DesignInArgument<string> Culture { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.Encoding"/>
    public DesignInArgument<string> Encoding { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.Compression"/>
    public DesignProperty<ParquetCompression> Compression { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.RowGroupSize"/>
    public DesignInArgument<int> RowGroupSize { get; set; } = new();

    /// <inheritdoc cref="ConvertCsvToParquet.RowCount"/>
    public DesignOutArgument<long> RowCount { get; set; } = new();

    /// <summary>Orders the properties and shows the important ones on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Label(DisplayName);
        Configure(SourceFile, 0, "Source file", ConvertCsvToParquet.SourceFileDescription, required: true);
        Configure(TargetFile, 1, "Target file", ConvertCsvToParquet.TargetFileDescription, required: true);
        Configure(ColumnTypes, 2, "Column types", ConvertCsvToParquet.ColumnTypesDescription, principal: true);
        Configure(Delimiter, 3, "Delimiter", Input.DelimiterDescription);
        Configure(HasHeader, 4, "Has header", ConvertCsvToParquet.HasHeaderDescription);
        Configure(Culture, 5, "Culture", ConvertCsvToParquet.CultureDescription);
        Configure(Encoding, 6, "Encoding", ConvertCsvToParquet.EncodingDescription);
        Configure(Compression, 7, "Compression", ConvertCsvToParquet.CompressionDescription);
        Choose(Compression);
        Configure(RowGroupSize, 8, "Row group size", ConvertCsvToParquet.RowGroupSizeDescription);
        Configure(RowCount, 9, "Row count", ConvertCsvToParquet.RowCountDescription);
    }
}

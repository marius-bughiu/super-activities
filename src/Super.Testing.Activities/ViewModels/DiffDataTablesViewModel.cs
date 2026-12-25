using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;

namespace Super.Testing.Activities.ViewModels;

/// <summary>Studio designer for <see cref="DiffDataTables"/>.</summary>
public sealed class DiffDataTablesViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public DiffDataTablesViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="DiffDataTables.Expected"/>
    public DesignInArgument<DataTable> Expected { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.Actual"/>
    public DesignInArgument<DataTable> Actual { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.KeyColumns"/>
    public DesignInArgument<IEnumerable<string>> KeyColumns { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.IgnoredColumns"/>
    public DesignInArgument<IEnumerable<string>> IgnoredColumns { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.CheckRowOrder"/>
    public DesignInArgument<bool> CheckRowOrder { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.NumericTolerance"/>
    public DesignInArgument<double> NumericTolerance { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.DateTolerance"/>
    public DesignInArgument<TimeSpan> DateTolerance { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.IgnoreCase"/>
    public DesignInArgument<bool> IgnoreCase { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.TrimText"/>
    public DesignInArgument<bool> TrimText { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.EmptyEqualsNull"/>
    public DesignInArgument<bool> EmptyEqualsNull { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.ConvertText"/>
    public DesignInArgument<bool> ConvertText { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.MaxDifferences"/>
    public DesignInArgument<int> MaxDifferences { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.AreEqual"/>
    public DesignOutArgument<bool> AreEqual { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.Differences"/>
    public DesignOutArgument<DataTable> Differences { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.DifferenceCount"/>
    public DesignOutArgument<long> DifferenceCount { get; set; } = new();
    /// <inheritdoc cref="DiffDataTables.DuplicateKeys"/>
    public DesignOutArgument<int> DuplicateKeys { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        TestingDesigner.Name(DisplayName);
        TestingDesigner.Configure(Expected, 0, "Expected", DiffDataTables.ExpectedDescription, required: true);
        TestingDesigner.Configure(Actual, 1, "Actual", DiffDataTables.ActualDescription, required: true);
        TestingDesigner.Configure(KeyColumns, 2, "Key columns", DiffDataTables.KeyColumnsDescription, principal: true);
        TestingDesigner.Configure(IgnoredColumns, 3, "Ignored columns", DiffDataTables.IgnoredColumnsDescription);
        TestingDesigner.Configure(CheckRowOrder, 4, "Check row order", DiffDataTables.CheckRowOrderDescription);
        TestingDesigner.Configure(NumericTolerance, 5, "Numeric tolerance", DiffDataTables.NumericToleranceDescription);
        TestingDesigner.Configure(DateTolerance, 6, "Date tolerance", DiffDataTables.DateToleranceDescription);
        TestingDesigner.Configure(IgnoreCase, 7, "Ignore case", DiffDataTables.IgnoreCaseDescription);
        TestingDesigner.Configure(TrimText, 8, "Trim text", DiffDataTables.TrimTextDescription);
        TestingDesigner.Configure(EmptyEqualsNull, 9, "Empty equals null", DiffDataTables.EmptyEqualsNullDescription);
        TestingDesigner.Configure(ConvertText, 10, "Convert text", DiffDataTables.ConvertTextDescription);
        TestingDesigner.Configure(MaxDifferences, 11, "Maximum differences", DiffDataTables.MaxDifferencesDescription);
        TestingDesigner.Configure(AreEqual, 12, "Are equal", DiffDataTables.AreEqualDescription, principal: true);
        TestingDesigner.Configure(Differences, 13, "Differences", DiffDataTables.DifferencesDescription, principal: true);
        TestingDesigner.Configure(DifferenceCount, 14, "Difference count", DiffDataTables.DifferenceCountDescription);
        TestingDesigner.Configure(DuplicateKeys, 15, "Duplicate keys", DiffDataTables.DuplicateKeysDescription);
    }
}

using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ExtractIocs"/>.</summary>
public sealed class ExtractIocsViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ExtractIocsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ExtractIocs.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();
    /// <inheritdoc cref="ExtractIocs.ExcludeNonPublic"/>
    public DesignInArgument<bool> ExcludeNonPublic { get; set; } = new();
    /// <inheritdoc cref="ExtractIocs.IncludeUncertain"/>
    public DesignInArgument<bool> IncludeUncertain { get; set; } = new();
    /// <inheritdoc cref="ExtractIocs.IncludeDuplicates"/>
    public DesignInArgument<bool> IncludeDuplicates { get; set; } = new();
    /// <inheritdoc cref="ExtractIocs.SuffixListPath"/>
    public DesignInArgument<string> SuffixListPath { get; set; } = new();
    /// <inheritdoc cref="ExtractIocs.Indicators"/>
    public DesignOutArgument<Indicator[]> Indicators { get; set; } = new();
    /// <inheritdoc cref="ExtractIocs.Table"/>
    public DesignOutArgument<DataTable> Table { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Text, 0, "Text", ExtractIocs.TextDescription, required: true);
        SecOpsDesigner.Configure(ExcludeNonPublic, 1, "Exclude non-public addresses", ExtractIocs.ExcludeNonPublicDescription);
        SecOpsDesigner.Configure(IncludeUncertain, 2, "Include uncertain values", ExtractIocs.IncludeUncertainDescription);
        SecOpsDesigner.Configure(IncludeDuplicates, 3, "Include duplicates", ExtractIocs.IncludeDuplicatesDescription);
        SecOpsDesigner.Configure(SuffixListPath, 4, "Public Suffix List file", ExtractIocs.SuffixListPathDescription);
        SecOpsDesigner.Configure(Indicators, 5, "Indicators", ExtractIocs.IndicatorsDescription, principal: true);
        SecOpsDesigner.Configure(Table, 6, "Table", ExtractIocs.TableDescription);
    }
}

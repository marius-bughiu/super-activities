using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="DefangIndicators"/>.</summary>
public sealed class DefangIndicatorsViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public DefangIndicatorsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="DefangIndicators.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();
    /// <inheritdoc cref="DefangIndicators.IncludeUncertain"/>
    public DesignInArgument<bool> IncludeUncertain { get; set; } = new();
    /// <inheritdoc cref="DefangIndicators.SuffixListPath"/>
    public DesignInArgument<string> SuffixListPath { get; set; } = new();
    /// <inheritdoc cref="DefangIndicators.Result"/>
    public DesignOutArgument<string> Result { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Text, 0, "Text", DefangIndicators.TextDescription, required: true);
        SecOpsDesigner.Configure(IncludeUncertain, 1, "Include uncertain values", DefangIndicators.IncludeUncertainDescription);
        SecOpsDesigner.Configure(SuffixListPath, 2, "Public Suffix List file", ExtractIocs.SuffixListPathDescription);
        SecOpsDesigner.Configure(Result, 3, "Result", DefangIndicators.ResultDescription, principal: true);
    }
}

using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RefangIndicators"/>.</summary>
public sealed class RefangIndicatorsViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RefangIndicatorsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RefangIndicators.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();
    /// <inheritdoc cref="RefangIndicators.SuffixListPath"/>
    public DesignInArgument<string> SuffixListPath { get; set; } = new();
    /// <inheritdoc cref="RefangIndicators.Result"/>
    public DesignOutArgument<string> Result { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Text, 0, "Text", DefangIndicators.TextDescription, required: true);
        SecOpsDesigner.Configure(SuffixListPath, 1, "Public Suffix List file", ExtractIocs.SuffixListPathDescription);
        SecOpsDesigner.Configure(Result, 2, "Result", RefangIndicators.ResultDescription, principal: true);
    }
}

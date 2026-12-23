using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ClassifyIndicator"/>.</summary>
public sealed class ClassifyIndicatorViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ClassifyIndicatorViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ClassifyIndicator.Value"/>
    public DesignInArgument<string> Value { get; set; } = new();
    /// <inheritdoc cref="ClassifyIndicator.SuffixListPath"/>
    public DesignInArgument<string> SuffixListPath { get; set; } = new();
    /// <inheritdoc cref="ClassifyIndicator.IsIndicator"/>
    public DesignOutArgument<bool> IsIndicator { get; set; } = new();
    /// <inheritdoc cref="ClassifyIndicator.Indicator"/>
    public DesignOutArgument<Indicator?> Indicator { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Value, 0, "Value", ClassifyIndicator.ValueDescription, required: true);
        SecOpsDesigner.Configure(SuffixListPath, 1, "Public Suffix List file", ExtractIocs.SuffixListPathDescription);
        SecOpsDesigner.Configure(IsIndicator, 2, "Is indicator", ClassifyIndicator.IsIndicatorDescription);
        SecOpsDesigner.Configure(Indicator, 3, "Indicator", ClassifyIndicator.IndicatorDescription, principal: true);
    }
}

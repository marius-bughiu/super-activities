using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="MatchIndicators"/>.</summary>
public sealed class MatchIndicatorsViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public MatchIndicatorsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="MatchIndicators.Indicators"/>
    public DesignInArgument<object> Indicators { get; set; } = new();
    /// <inheritdoc cref="MatchIndicators.List"/>
    public DesignInArgument<object> List { get; set; } = new();
    /// <inheritdoc cref="MatchIndicators.Column"/>
    public DesignInArgument<string> Column { get; set; } = new();
    /// <inheritdoc cref="MatchIndicators.IncludeSubdomains"/>
    public DesignInArgument<bool> IncludeSubdomains { get; set; } = new();
    /// <inheritdoc cref="MatchIndicators.Matches"/>
    public DesignOutArgument<IndicatorMatch[]> Matches { get; set; } = new();
    /// <inheritdoc cref="MatchIndicators.Unmatched"/>
    public DesignOutArgument<Indicator[]> Unmatched { get; set; } = new();
    /// <inheritdoc cref="MatchIndicators.Unrecognized"/>
    public DesignOutArgument<string[]> Unrecognized { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Indicators, 0, "Indicators", MatchIndicators.IndicatorsDescription, required: true);
        SecOpsDesigner.Configure(List, 1, "List", MatchIndicators.ListDescription, required: true);
        SecOpsDesigner.Configure(Column, 2, "Column", MatchIndicators.ColumnDescription);
        SecOpsDesigner.Configure(IncludeSubdomains, 3, "Include subdomains", MatchIndicators.IncludeSubdomainsDescription);
        SecOpsDesigner.Configure(Matches, 4, "Matches", MatchIndicators.MatchesDescription, principal: true);
        SecOpsDesigner.Configure(Unmatched, 5, "Unmatched", MatchIndicators.UnmatchedDescription);
        SecOpsDesigner.Configure(Unrecognized, 6, "Unrecognized", MatchIndicators.UnrecognizedDescription);
    }
}

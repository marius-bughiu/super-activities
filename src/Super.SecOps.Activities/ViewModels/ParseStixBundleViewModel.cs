using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ParseStixBundle"/>.</summary>
public sealed class ParseStixBundleViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ParseStixBundleViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ParseStixBundle.Bundle"/>
    public DesignInArgument<string> Bundle { get; set; } = new();
    /// <inheritdoc cref="ParseStixBundle.Indicators"/>
    public DesignOutArgument<Indicator[]> Indicators { get; set; } = new();
    /// <inheritdoc cref="ParseStixBundle.Patterns"/>
    public DesignOutArgument<StixIndicator[]> Patterns { get; set; } = new();
    /// <inheritdoc cref="ParseStixBundle.Relationships"/>
    public DesignOutArgument<StixRelationship[]> Relationships { get; set; } = new();
    /// <inheritdoc cref="ParseStixBundle.Tlp"/>
    public DesignOutArgument<TlpLevel> Tlp { get; set; } = new();
    /// <inheritdoc cref="ParseStixBundle.SkippedIds"/>
    public DesignOutArgument<string[]> SkippedIds { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Bundle, 0, "Bundle", ParseStixBundle.BundleDescription, required: true);
        SecOpsDesigner.Configure(Indicators, 1, "Indicators", ParseStixBundle.IndicatorsDescription, principal: true);
        SecOpsDesigner.Configure(Patterns, 2, "Patterns", ParseStixBundle.PatternsDescription);
        SecOpsDesigner.Configure(Relationships, 3, "Relationships", ParseStixBundle.RelationshipsDescription);
        SecOpsDesigner.Configure(Tlp, 4, "TLP label", ParseStixBundle.TlpDescription);
        SecOpsDesigner.Configure(SkippedIds, 5, "Skipped IDs", ParseStixBundle.SkippedIdsDescription);
    }
}

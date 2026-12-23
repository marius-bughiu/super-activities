using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="BuildStixBundle"/>.</summary>
public sealed class BuildStixBundleViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public BuildStixBundleViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="BuildStixBundle.Indicators"/>
    public DesignInArgument<object> Indicators { get; set; } = new();
    /// <inheritdoc cref="BuildStixBundle.Tlp"/>
    public DesignProperty<TlpLevel> Tlp { get; set; } = new();
    /// <inheritdoc cref="BuildStixBundle.CreatedBy"/>
    public DesignInArgument<string> CreatedBy { get; set; } = new();
    /// <inheritdoc cref="BuildStixBundle.ValidFrom"/>
    public DesignInArgument<DateTime> ValidFrom { get; set; } = new();
    /// <inheritdoc cref="BuildStixBundle.ValidUntil"/>
    public DesignInArgument<DateTime> ValidUntil { get; set; } = new();
    /// <inheritdoc cref="BuildStixBundle.Bundle"/>
    public DesignOutArgument<string> Bundle { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Indicators, 0, "Indicators", BuildStixBundle.IndicatorsDescription, required: true);
        SecOpsDesigner.Configure(Tlp, 1, "TLP label", BuildStixBundle.TlpDescription, principal: true);
        SecOpsDesigner.Configure(CreatedBy, 2, "Created by", BuildStixBundle.CreatedByDescription);
        SecOpsDesigner.Configure(ValidFrom, 3, "Valid from", BuildStixBundle.ValidFromDescription);
        SecOpsDesigner.Configure(ValidUntil, 4, "Valid until", BuildStixBundle.ValidUntilDescription);
        SecOpsDesigner.Configure(Bundle, 5, "Bundle", BuildStixBundle.BundleDescription, principal: true);
        Tlp.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Tlp.ConfigureDataSource(static source => source
            .WithId(static level => level.ToString())
            .WithLabel(static level => level switch
            {
                TlpLevel.None => "None",
                TlpLevel.AmberStrict => "TLP:AMBER+STRICT",
                _ => "TLP:" + level.ToString().ToUpperInvariant()
            })
            .WithData(Enum.GetValues<TlpLevel>()));
    }
}

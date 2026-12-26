using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for the connection settings of the activities that read events from Orchestrator.</summary>
public abstract class OrchestratorEventViewModel : DesignPropertiesViewModel
{
    private protected OrchestratorEventViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions.</summary>
    public DesignProperty<string> Note { get; set; } = new();
    /// <inheritdoc cref="OrchestratorEventActivity.Scope"/>
    public DesignInArgument<string> Scope { get; set; } = new();
    /// <inheritdoc cref="OrchestratorEventActivity.OrchestratorUrl"/>
    public DesignInArgument<string> OrchestratorUrl { get; set; } = new();
    /// <inheritdoc cref="OrchestratorEventActivity.IncludeRawRecord"/>
    public DesignInArgument<bool> IncludeRawRecord { get; set; } = new();

    /// <summary>Configures the connection below the settings of the activity.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.Configure(Scope, 20, "Scope", OrchestratorEventActivity.ScopeDescription);
        SecurityDesigner.Configure(OrchestratorUrl, 21, "Orchestrator URL", OrchestratorEventActivity.UrlDescription);
        SecurityDesigner.Configure(IncludeRawRecord, 22, "Include Raw Record", OrchestratorEventActivity.RawDescription);
    }

    private protected static void Choose(DesignProperty<OrchestratorEventSource> property, params OrchestratorEventSource[] sources)
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source.WithId(static value => value.ToString()).WithLabel(static value => value switch
        {
            OrchestratorEventSource.TenantAudit => "Tenant audit",
            OrchestratorEventSource.OrganizationAudit => "Organization audit",
            OrchestratorEventSource.UnifiedOrganizationAudit => "Organization audit (new audit pages)",
            _ => "Jobs of a folder"
        }).WithData(sources));
    }
}

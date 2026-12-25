using System.Activities.DesignViewModels;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadOrchestratorAuditEvents"/>.</summary>
public sealed class ReadOrchestratorAuditEventsViewModel : ReadEventsViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadOrchestratorAuditEventsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadOrchestratorAuditEvents.Source"/>
    public DesignProperty<OrchestratorEventSource> Source { get; set; } = new();
    /// <inheritdoc cref="ReadOrchestratorAuditEvents.Organization"/>
    public DesignInArgument<string> Organization { get; set; } = new();

    /// <summary>Configures the choice of the audit.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.Configure(Source, 1, "Source", ReadOrchestratorAuditEvents.SourceDescription, principal: true);
        Choose(Source, OrchestratorEventSource.TenantAudit, OrchestratorEventSource.OrganizationAudit, OrchestratorEventSource.UnifiedOrganizationAudit);
        SecurityDesigner.Configure(Organization, 2, "Organization", OrchestratorEventActivity.OrganizationDescription);
    }
}

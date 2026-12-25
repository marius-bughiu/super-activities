namespace Super.Siem.Activities;

/// <summary>The list of events in Orchestrator that an activity reads.</summary>
public enum OrchestratorEventSource
{
    /// <summary>The audit of the tenant, as on its Audit page. Needs the permission Audit: View on the tenant.</summary>
    TenantAudit,
    /// <summary>The audit of the organization with user, role and sign-in changes. Needs an external application with PM.Audit.Read.</summary>
    OrganizationAudit,
    /// <summary>The same for an organization in Automation Cloud with the new audit pages.</summary>
    UnifiedOrganizationAudit,
    /// <summary>The jobs of one folder. Needs the permission Jobs: View in it.</summary>
    Jobs
}

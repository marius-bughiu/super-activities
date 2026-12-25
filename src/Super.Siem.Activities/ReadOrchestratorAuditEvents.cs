using System.Activities;
using System.ComponentModel;
using Super.Orchestrator;

namespace Super.Siem.Activities;

/// <summary>Reads the audit of a tenant or an organization without its call parameters.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Reads the audit of a tenant or an organization as security events.")]
public sealed class ReadOrchestratorAuditEvents : ReadEventsActivity
{
    private const string DefaultDisplayName = "Read Orchestrator Audit Events";
    internal const string SourceDescription = "The audit to read. The audit of an organization needs an external application with the scope PM.Audit.Read.";

    /// <summary>Creates a Read Orchestrator Audit Events activity.</summary>
    public ReadOrchestratorAuditEvents() => DisplayName = DefaultDisplayName;

    /// <summary>The audit to read. Jobs is not allowed here.</summary>
    [Description(SourceDescription)]
    public OrchestratorEventSource Source { get; set; }

    /// <summary>Only for the organization audit of a standalone installation: the name or ID of the organization.</summary>
    [Description(OrganizationDescription)]
    public InArgument<string>? Organization { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Source == OrchestratorEventSource.Jobs || !Enum.IsDefined(Source)) metadata.AddValidationError("Select an audit. Use Read Job Events for jobs.");
    }

    private protected override (OrchestratorEventSource, OrchestratorFolder?, string?) Describe(ActivityContext context) =>
        (Source, null, Text(Organization, context));
}

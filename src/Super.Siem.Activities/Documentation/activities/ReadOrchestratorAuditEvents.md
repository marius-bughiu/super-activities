## Placement

Use this activity in a workflow that examines the audit itself, for example to report the changes of one day. To send the
audit to a SIEM, use **Forward Orchestrator Events**, which remembers its position. Place **Super Initialize** first in
each entry point for **SUPER-001**.

This activity only reads. It works without an enabled forwarder.

## Minimal example

```xml
<siem:ReadOrchestratorAuditEvents
    xmlns:siem="clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities"
    Source="TenantAudit" Scope="OR.Audit.Read" From="[System.DateTimeOffset.UtcNow.AddHours(-1)]" />
```

Bind **Records** to a variable with the type `String[]`.

## Choose the identity

Without **Orchestrator URL** the Robot supplies the token. Set **Scope** to the scopes that it needs. With **Orchestrator
URL** the activity uses an external application. Supply its client ID and secret through the settings
`Super.Orchestrator.ClientId` and `Super.Orchestrator.ClientSecret`. The
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md#permissions) lists the permissions.

**Source** selects the audit of the tenant or of the organization. The organization always needs an external application with the
scope `PM.Audit.Read`. On a standalone installation also set **Organization**. Choose the source for the new audit pages only if your organization in
Automation Cloud has them.

## Read a long period

**From** is included and **To** is not. Without **To** the activity reads up to one minute before the time of the server. If there
are more than 5,000 entries, it returns the first part. **Read Until** tells where it ends. Repeat the step from there. The source `OrganizationAudit` cannot filter by time, so each
step reads from the newest entry back to **From**. Use short periods for it.

## Use the records

Each item of **Records** is a JSON object in the
[security event format](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/security/1.2.0.md#orchestrator-events).
It names persons, so do not log it. **Include Raw Record** adds the record of Orchestrator after redaction.

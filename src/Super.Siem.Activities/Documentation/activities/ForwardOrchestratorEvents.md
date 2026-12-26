## Placement

Place **Super Initialize** first in each entry point for **SUPER-001**. Use this activity in a separate process with a time
trigger. The [Super Audit Forwarder](https://github.com/marius-bughiu/super-activities/blob/main/samples/super-audit-forwarder/README.md)
is ready to use.

It needs a forwarder that the operator of the machine has enabled, with a destination that takes all events. Without that it
reads nothing and **Completed** is false.

## Minimal example

```xml
<siem:ForwardOrchestratorEvents
    xmlns:siem="clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities"
    Source="TenantAudit" Scope="OR.Audit.Read OR.Assets"
    CheckpointAsset="SuperTenantAuditCheckpoint" CheckpointFolder="Super Audit Forwarder" />
```

Create a **Text** asset with the value `{}` and bind **Completed** to a Boolean variable.

## Choose the identity

Without **Orchestrator URL** the Robot supplies the token. Set **Scope** to the scopes that it needs. With **Orchestrator
URL** the activity uses an external application. Supply its client ID and secret through the settings
`Super.Orchestrator.ClientId` and `Super.Orchestrator.ClientSecret`. The
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md#permissions) lists the permissions.

**Checkpoint Scope** is for a checkpoint that needs another scope than the events. The organization audit always needs an
external application with the scope `PM.Audit.Read`.

## Keep the position

The activity stores its position in **Checkpoint Asset** after every destination has confirmed the events. If the job is
stopped or a destination fails, the next run sends them again with the same `security.id`. Use one asset for each source and
folder, and never run two jobs with the same asset at the same time.

If the checkpoint is later than the time of the server, the activity reads nothing and reports `SUPER-D041`. The clock of the server
was wrong or somebody edited the asset. The
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md#limits-of-the-checkpoint) explains
how to send the missing events.

**Start** sets where the first run begins. **Overlap Minutes** is the time that each run reads again to find records that
Orchestrator stored late.

## Check the result

**Completed** is true when everything up to the start of the step was sent. If it is false, fail the job and look for `SUPER-D040` or
`SUPER-D041` in its log. **Forwarded Count** is the number of confirmed events.

The events name persons. Read the
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md#personal-data-that-leaves-orchestrator)
before you turn this on.

# Super Audit Forwarder

[Main.xaml](Main.xaml) is a process for a time trigger. Each run sends the new entries of the tenant audit to the
security destinations of the Robot machine. It can also send the job events of one folder and the audit of the
organization. An asset for each source remembers the position. If a destination does not confirm, the job fails and the
next run sends the same events again.

Read the [guide](../../docs/orchestrator-events.md) first. It explains the permissions, the personal data in the
events and when Data Export is the better choice.

## Set it up

1. Create a folder that only the forwarder uses, such as `Super Audit Forwarder`. Its Robot account can read the audit of
   the whole tenant, so nobody else should start processes there.
2. In this folder create the **Text** assets below with the value `{}`. Leave out the ones you do not need.

   | Asset | For |
   | --- | --- |
   | `SuperTenantAuditCheckpoint` | Tenant audit |
   | `SuperJobCheckpoint` | Job events |
   | `SuperOrganizationAuditCheckpoint` | Organization audit |

3. Give the Robot account the [permissions](../../docs/orchestrator-events.md#permissions).
4. On the Robot machine, [turn on](../../docs/security-events.md) the forwarder and a destination that confirms all events.
5. Create a Windows or cross-platform project named `Super Audit Forwarder`, install `M.Super.Siem.Activities` and use
   **Main.xaml** as the entry point. For the organization audit also set the client ID and the secret of the
   [external application](../../docs/orchestrator-events.md#organization-audit).
6. Publish the process to the folder and set its arguments.

   | Argument | Value |
   | --- | --- |
   | `in_CheckpointFolder` | Path of the folder, such as `Super Audit Forwarder` |
   | `in_RobotScope` | Scope of the Robot token for the audit, the jobs and the assets |
   | `in_JobFolder` | Path of a folder with jobs. Empty skips them. |
   | `in_OrganizationUrl` | Address of the tenant, such as `https://cloud.uipath.com/acme/ops/orchestrator_`. Empty skips the organization audit. |
   | `in_Organization` | Name or ID of the organization. Required for the organization audit of a standalone Orchestrator. Leave it empty for Automation Cloud and Automation Suite. |

7. Add a time trigger, for example every 15 minutes. Give the folder one unattended runtime, so that two jobs never run at
   the same time.
8. Set an alert for failed jobs of this process.

If your organization in Automation Cloud has the [new audit pages](../../docs/orchestrator-events.md#sources), set **Source** of the step
**Forward the organization audit** to `UnifiedOrganizationAudit`. If the step has already run with the other source, set its checkpoint
asset to `{}` again.

To forward the jobs of several folders, copy the step **Forward the job events** and give each copy its own asset.

A step that throws ends the run, so the sources after it wait for the next one. Use one process for each source if they must
not depend on each other.

## What the repository tests

After the [Release build](../../CONTRIBUTING.md#build-and-test), run this from the repository root.

```sh
dotnet test tests/Super.Siem.Activities.Tests -c Release -f net10.0 --no-build --filter FullyQualifiedName~AuditForwarderSampleTests
```

[AuditForwarderSampleTests](../../tests/Super.Siem.Activities.Tests/AuditForwarderSampleTests.cs) runs this workflow with all
three sources against a model of Orchestrator, with the addresses of Automation Cloud and of a standalone installation, and once more with a destination that refuses the events. The process has not run on a
licensed Robot. The [live checks](../../docs/robot-compatibility.md#verify-the-orchestrator-forwarder) list what to verify there.

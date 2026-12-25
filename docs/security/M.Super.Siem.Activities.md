# M.Super.Siem.Activities

The **Security Event Forwarder** writes one record per security-relevant step for your security monitoring (SIEM). It is off by
default. The operator chooses one or more destinations.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| Your [Splunk](../splunk.md) HTTP Event Collector, at `/services/collector/event` below `SUPER_SIEM_SPLUNK_URL` | The operator sets this address | The [records](#data) and the token. If `Acknowledge` is on, also requests for the state of a batch. |
| The same server | A workflow runs [Check Super Connections](../outbound-http.md#check-the-connection-on-demand) | A HEAD request without records or the token |
| Orchestrator, as described for [M.Super.Extensions.Core](M.Super.Extensions.Core.md#destinations) | A workflow runs one of the activities for [Orchestrator events](../orchestrator-events.md) | Read requests for the audit or for the jobs of a folder. **Forward Orchestrator Events** also reads and changes one text asset, its checkpoint. |
| The sinks in the project, such as [Application Insights](M.Super.AppInsights.Activities.md#records-from-other-packages) | `SUPER_SIEM_REGISTERED_SINKS=true` | The records |

The address must start with `https://` unless it is on the same computer. Requests use the [network settings](../outbound-http.md), and
redirects are refused.

These destinations stay on the machine, and your own collector takes the records from there:

- a [local file](#local-files)
- the [Windows event log](../event-log.md) `SuperActivities` and Event Tracing for Windows, with `SUPER_SIEM_EVENT_LOG_ENABLED=true`
- the standard output of the job on Linux, with `SUPER_SIEM_STANDARD_OUTPUT_ENABLED=true`

## Data

Each record has up to 64 KiB. The [field list](../telemetry/security/1.2.0.md#fields) is complete. In short:

- time, ID, type, category and outcome of the event
- process name and version, **machine name**, **user name**, and the Robot, folder, tenant and organization labels
- name, class, ID and duration of the activity, and the type of the exception without its message
- input values only with `SUPER_SIEM_CAPTURE_INPUTS=true`
- business properties that the project names, up to 16
- the ID, version and hash of the [signed policy](../signed-policy.md) that applies to the job
- **who did what in Orchestrator, with name, email address and IP address**, and the jobs of a folder. Only the activities for Orchestrator events
  create these records, and [the names are not masked](../orchestrator-events.md#personal-data-that-leaves-orchestrator).
- commands, AI calls and problems with the signed policy, if they happen

Text passes the [redaction rules](../telemetry-capture.md), which can miss personal data.

## Local files

`super-security-*.jsonl` in a directory that the operator chooses. See
[security events](local-artifacts.md#security-events) for retention and removal. Windows writes the
[event log](local-artifacts.md#windows-event-log) after an administrator registered it with the script in the package.

## Secrets

The Splunk token, in `SUPER_SIEM_SPLUNK_TOKEN` or in an asset that the operator names there. Super ignores a token that is written in the machine
file or in a project, and no message contains it. The other destinations need none.
The activities for Orchestrator events use the identity of the Robot or an external application with
[its secret](M.Super.Extensions.Core.md#secrets). Give a collector its own credentials outside the Robot.

## Permissions

- The account that runs the job creates, appends to and deletes files in the directory.
- The collector needs read access.
- An administrator registers the event log once. The job needs no administrator rights. By default every signed-in user can add events to
  this log, so an event there does not prove that Super wrote it.
- At Splunk, a token that may write to one index.
- For Orchestrator events, read access to the audit or the jobs, and read and write access to the asset with the checkpoint. This identity can read the
  audit of the whole tenant, so [give it a folder of its own](../orchestrator-events.md#permissions).

## Cryptography

TLS for connections, from [M.Super.Extensions.Core](M.Super.Extensions.Core.md#cryptography). SHA-256 makes the ID of an Orchestrator event,
which is the same in every run.

The files are plain text and **have no protection against changes** by the Robot account or a local
administrator. Collect them quickly. For a signed chain of the same records use the
[audit trail](M.Super.Audit.Activities.md).

## When it fails

It fails open. A job never fails because an event could not be written. An invalid setting turns the forwarder off with
the code `SUPER-D014`. A mistake in the settings for Splunk or the event log costs only this destination. Records for Splunk wait in memory and
are lost if the server stays away until the job ends. The end of a run waits up to five seconds for the last records.

**Forward Orchestrator Events** is an exception. The step fails if Orchestrator refuses a request. It moves its checkpoint only after every
destination has confirmed the events, so the next run repeats what did not arrive.

Only the environment and the [machine file](../machine-configuration.md) can turn it on, choose the directory or allow inputs.
A project can still change which steps count, or leave out the package or **Super Initialize**. The guide shows how to
[take the first choice away and find such projects](../security-events.md#keep-a-project-from-removing-events).

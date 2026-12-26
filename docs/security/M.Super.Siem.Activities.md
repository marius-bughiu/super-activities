# M.Super.Siem.Activities

The **Security Event Forwarder** writes one record per security-relevant step for your security monitoring (SIEM). It is off by
default. The operator chooses one or more destinations.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| Your [Splunk](../splunk.md) HTTP Event Collector, at `/services/collector/event` below `SUPER_SIEM_SPLUNK_URL` | The operator sets this address | The [records](#data) and the token. If `Acknowledge` is on, also requests for the state of a batch. |
| Your [Microsoft Sentinel](../sentinel.md) endpoint: a host below `ingest.monitor.azure.com`, `ingest.monitor.azure.us` for Azure Government or `ingest.monitor.azure.cn` for Azure operated by 21Vianet | The operator sets `SUPER_SIEM_SENTINEL_ENDPOINT` and `SUPER_SIEM_SENTINEL_RULE_ID` | The records and an access token |
| `https://login.microsoftonline.com`, or `https://login.microsoftonline.us` or `https://login.partner.microsoftonline.cn` for the other clouds | The operator names an application for Sentinel | Tenant ID, client ID and a client secret, a signed assertion or the token of another identity provider. The scope names `https://monitor.azure.com` or the name of the other cloud, which gets no request. |
| `http://169.254.169.254`, or the address that the machine has in `IDENTITY_ENDPOINT` | The operator names no application for Sentinel | A request for a token of the managed identity. App Service also expects the key in `IDENTITY_HEADER`. With the agent of Azure Arc, which sets `IMDS_ENDPOINT`, the address must be on the same computer, and Super reads a key file of the agent. |
| Your [syslog receiver](../syslog.md), at the host and port in `SUPER_SIEM_SYSLOG_ADDRESS` | The operator sets this address | The records. If the receiver asks for it, also the client certificate of the network settings. |
| The server for Splunk or Sentinel | A workflow runs [Check Super Connections](../outbound-http.md#check-the-connection-on-demand) | A HEAD request without records or a token |
| Orchestrator, as described for [M.Super.Extensions.Core](M.Super.Extensions.Core.md#destinations) | A workflow runs one of the activities for [Orchestrator events](../orchestrator-events.md) | Read requests for the audit or for the jobs of a folder. **Forward Orchestrator Events** also reads and changes one text asset, its checkpoint. |
| The sinks in the project, such as [Application Insights](M.Super.AppInsights.Activities.md#records-from-other-packages) | `SUPER_SIEM_REGISTERED_SINKS=true` | The records |

The address for Splunk must start with `https://` unless it is on the same computer. The one for Sentinel must be
one of the hosts in the table. The shared code for the sign-in also contains `https://storage.azure.com`, which only the
[audit trail](M.Super.Audit.Activities.md) uses. Requests use the [network settings](../outbound-http.md), and
redirects are refused.

Syslog uses TLS 1.2 or 1.3 with an address that starts with `tls://`. With `tcp://` the records travel **without encryption**, also to
another computer. Only the operator can choose that. Syslog takes the certificates from the network settings and never uses their proxy.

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
The column names for Sentinel, `Sentinel.columns.json`, are part of the DLL and are never written.

## Secrets

- The Splunk token, in `SUPER_SIEM_SPLUNK_TOKEN`
- For an application that sends to Sentinel, `SUPER_SIEM_SENTINEL_CLIENT_SECRET` or `SUPER_SIEM_SENTINEL_CERTIFICATE_PASSWORD`. Prefer a managed
  identity, which needs neither. Every process on that machine can use it.

Each one can also be in an asset that the operator names there. Super ignores a secret that is written in the machine
file or in a project, and no message contains it. The other destinations need none. A client certificate for syslog stays in the certificate store of the machine or user.
The activities for Orchestrator events use the identity of the Robot or an external application with
[its secret](M.Super.Extensions.Core.md#secrets). Give a collector its own credentials outside the Robot.

## Permissions

- The account that runs the job creates, appends to and deletes files in the directory.
- The collector needs read access.
- An administrator registers the event log once. The job needs no administrator rights. By default every signed-in user can add events to
  this log, so an event there does not prove that Super wrote it.
- At Splunk, a token that may write to one index.
- At Azure, the role **Monitoring Metrics Publisher** on one data collection rule. It can send events and not read them.
- At a syslog receiver, nothing except its input and a client certificate if it asks for one.
- For Orchestrator events, read access to the audit or the jobs, and read and write access to the asset with the checkpoint. This identity can read the
  audit of the whole tenant, so [give it a folder of its own](../orchestrator-events.md#permissions).

## Cryptography

TLS for connections, from [M.Super.Extensions.Core](M.Super.Extensions.Core.md#cryptography). Syslog opens its own TLS connection with the same
certificates and nothing below TLS 1.2. SHA-256 makes the ID of an Orchestrator event,
which is the same in every run, and the key of a token in memory. An application with a certificate signs its request to Azure with RSA. The
shared code also reads ECDSA certificates, and this package does not use them. An SHA-1 thumbprint only finds the certificate in its store, and
PKCS#12 opens a certificate file.

The files are plain text and **have no protection against changes** by the Robot account or a local
administrator. Collect them quickly. For a signed chain of the same records use the
[audit trail](M.Super.Audit.Activities.md).

## When it fails

It fails open. A job never fails because an event could not be written. An invalid setting turns the forwarder off with
the code `SUPER-D014`. A mistake in the settings for Splunk, Microsoft Sentinel, syslog or the event log costs only this destination. Records for
a server wait in memory and are lost if it stays away until the job ends. The end of a run waits up to five seconds for the last records.

**Forward Orchestrator Events** is an exception. The step fails if Orchestrator refuses a request. It moves its checkpoint only after every
destination has confirmed the events, so the next run repeats what did not arrive.

Only the environment and the [machine file](../machine-configuration.md) can turn it on, choose the directory or allow inputs.
A project can still change which steps count, or leave out the package or **Super Initialize**. The guide shows how to
[take the first choice away and find such projects](../security-events.md#keep-a-project-from-removing-events).

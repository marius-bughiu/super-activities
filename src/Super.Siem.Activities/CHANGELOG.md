# M.Super.Siem.Activities

## Unreleased

- Every event names the ID, version and hash of the operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md).
  A policy that is rejected, cannot be read or cannot be applied in full is an event of its own. These events have the IDs 202 to 204 in the event log.
- Add the opt-in [Security Event Forwarder](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-events.md).
  It records selected UiPath activities and the start and end of each run in private
  JSON Lines files with a limited count and age. It can also give the records to
  registered Super sinks. Only the operator of the machine can enable it.
- Write the same events to a [Windows event log and ETW](https://github.com/marius-bughiu/super-activities/blob/main/docs/event-log.md)
  or on Linux to standard output. Without further settings these destinations take only the
  start and end of each run and test events. `tools/Register-SuperEventLog.ps1` registers the
  log, changes its size and removes it. A machine without the log keeps the files and ETW.
- Send the events to the [Splunk HTTP Event Collector](https://github.com/marius-bughiu/super-activities/blob/main/docs/splunk.md)
  of Splunk Enterprise or Splunk Cloud. The operator sets the address, token, index, source type, source and host.
  Gzip and indexer acknowledgement are optional. **Send Splunk Event** sends a business event to
  Splunk alone and can choose its index and source type. **Check Super Connections** checks the route.
- **Forward Orchestrator Events** sends the [audit and job events of Orchestrator](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md)
  to every destination that confirms events and remembers its position in a text asset. **Read Orchestrator Audit
  Events** and **Read Job Events** return the events as records. Job arguments are never read. The event log uses the
  IDs 210 to 216.
- Send the events to [Microsoft Sentinel](https://github.com/marius-bughiu/super-activities/blob/main/docs/sentinel.md)
  through the Logs Ingestion API of Azure Monitor. The operator sets the endpoint and the data collection rule. A
  Robot signs in with a managed identity, workload identity federation, a certificate or a client secret.
  `tools/sentinel` has a Bicep template for the table, the rule and its role assignment, with query functions and
  parsers for ASIM. The template has not been deployed to a real workspace yet.
- Send the events to a [syslog receiver](https://github.com/marius-bughiu/super-activities/blob/main/docs/syslog.md) over TLS or,
  if the operator chooses it, plain TCP. The messages follow RFC 5424 and contain the JSON record, CEF or LEEF 2.0.
  The certificate is always checked. No real receiver has been tested yet.
- `Super.Siem.FlushTimeoutSeconds` sets the time that all destinations have together at the end of a run. The
  default is five seconds.
- Add **Send Security Event** for named business events and **Test Security Sink**
  to check that every destination works. The audit trail of M.Super.Audit.Activities
  records business events too, also while the forwarder is off.
- Write the [AI audit records](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-audit-records.md)
  of workflows and activities as `ai.call`, in the event log with the ID 172.
- Write `ai.budget`, ID 190, when a [budget for AI calls](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) is used up,
  and `ai.usage`, ID 191, with the AI calls, tokens, estimated units and cost of a run.
- Add project settings for the activity map and the allowed business properties.
- Publish version 1.2.0 of the [record format](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/security/1.2.0.md)
  with a JSON schema, a compatibility policy and reserved fields for hash chains, agent
  commands and Orchestrator events. Each record of a run has the process ID and creation
  time of its executor.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Siem.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

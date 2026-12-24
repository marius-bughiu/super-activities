# M.Super.Siem.Activities

## Unreleased

- Add the opt-in [Security Event Forwarder](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-events.md).
  It records selected UiPath activities and the start and end of each run in private
  JSON Lines files with a limited count and age. It can also give the records to
  registered Super sinks. Only the operator of the machine can enable it.
- Write the same events to a [Windows event log and ETW](https://github.com/marius-bughiu/super-activities/blob/main/docs/event-log.md)
  or on Linux to standard output. Without further settings these destinations take only the
  start and end of each run and test events. `tools/Register-SuperEventLog.ps1` registers the
  log, changes its size and removes it. A machine without the log keeps the files and ETW.
- Add **Send Security Event** for named business events and **Test Security Sink**
  to check that every destination works.
- Write the [AI audit records](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-audit-records.md)
  of workflows and activities as `ai.call`, in the event log with the ID 172.
- Add project settings for the activity map and the allowed business properties.
- Publish version 1.2.0 of the [record format](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/security/1.2.0.md)
  with a JSON schema, a compatibility policy and reserved fields for hash chains, agent
  commands and Orchestrator events. Each record of a run has the process ID and creation
  time of its executor.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

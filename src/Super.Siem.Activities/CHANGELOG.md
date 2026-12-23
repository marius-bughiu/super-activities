# M.Super.Siem.Activities

## Unreleased

- Add the opt-in [Security Event Forwarder](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-events.md).
  It records selected UiPath activities and the start and end of each run in private
  JSON Lines files with a limited count and age. It can also give the records to
  registered Super sinks. Only the operator of the machine can enable it.
- Add **Send Security Event** for named business events and **Test Security Sink**
  to check that every destination works.
- Add project settings for the activity map and the allowed business properties.
- Publish version 1.0.0 of the [record format](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/security/1.0.0.md)
  with a JSON schema, a compatibility policy and reserved fields for hash chains, AI records,
  agent commands and Orchestrator events.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

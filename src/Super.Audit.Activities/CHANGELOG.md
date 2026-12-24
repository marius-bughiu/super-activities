# M.Super.Audit.Activities

## Unreleased

- **Get Job Provenance** lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context.
- Get Job Provenance reports the running package, observed assemblies and host
  for workflows using Super Initialize. Compare with an optional Super CLI SBOM.
  Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
  and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
  before exporting production data.
- [Write AI Audit Record](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-audit-records.md)
  writes one record of a call to a model, a tool or an agent that another activity made. The
  record has a keyed hash of the prompt and the answer and never their text, unless the
  project turns on redacted previews.

# M.Super.Audit.Activities

## Unreleased

- **Get Job Provenance** lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context.
- Get Job Provenance reports the running package, observed assemblies and host
  for workflows using Super Initialize. Compare with an optional Super CLI SBOM.
  Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
  and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
  before exporting production data.

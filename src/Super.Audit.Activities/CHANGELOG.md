# M.Super.Audit.Activities

## Unreleased

- Keep a signed [audit trail](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-trail.md).
  Records of a job form a hash chain. Azure Key Vault, AWS KMS or a local certificate signs checkpoints, with an
  optional RFC 3161 timestamp, and the signed parts go to an Azure append blob container, an S3 bucket with
  Object Lock or a local folder. Only the operator of the machine can enable it. Check it with `super audit verify`.
- **Seal Evidence** records keyed hashes of the inputs and outputs of a control in the audit trail and never a value.
  **Attach Evidence File** stores a copy of a file of up to 4 GiB in the storage of the trail and records its SHA-256.
  Both do nothing while the trail is off. See the [evidence guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-evidence.md).
- Get Job Provenance reports the operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md) under `job.policy`.
- The policy can require the audit trail, forbid inputs in it, lower its checkpoint limits and raise its retention.
  A managed identity of an Azure VM, of App Service or of a server with Azure Arc can sign in to Azure.
- **Get Job Provenance** lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context.
- Get Job Provenance reports the running package, observed assemblies and host
  for workflows using Super Initialize. Compare with an optional Super CLI SBOM.
  Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
  and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
  before exporting production data.
- Each record of **Write AI Audit Record** also counts in the [AI usage](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) of M.Super.Governance.Activities.
- [Write AI Audit Record](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-audit-records.md)
  writes one record of a call to a model, a tool or an agent that another activity made. The
  record has a keyed hash of the prompt and the answer and never their text, unless the
  project turns on redacted previews.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Audit.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Audit.Activities

**Get Job Provenance** returns a JSON snapshot of the current workflow activation.
Use it to check which process package and assembly files the Robot could see.
A signer fingerprint identifies a certificate. Verify signatures and trust
separately when installing packages.

**Write AI Audit Record** keeps one record of a call to a model, a tool or an agent
that another activity made. By default the record has no text of the prompt or the
answer. The project setting **AI text previews** adds a short redacted part of both. See
[Audit records for AI calls](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-audit-records.md).

The **audit trail** keeps the security records of each job as a signed hash chain in storage that nobody can
change. It is off until the operator of the machine turns it on. It works with Azure Key Vault and Blob Storage and
with AWS KMS and S3, and was not tried on live accounts yet. The [audit trail guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-trail.md)
has the setup, the exact limits of the proof and the formats.

**Seal Evidence** records keyed hashes of the inputs and outputs of a control in that trail, and
**Attach Evidence File** stores a copy of a file next to it with its SHA-256 in the chain. `super audit verify`
checks both. See the [evidence guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-evidence.md).

## Record an inventory

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   and install this package directly in the process. It depends on M.Super.Extensions.
2. Start the entry point with **Super Initialize**. Installing this package
   opts the job into provenance collection at that step, including host and
   process metadata. Compatible registered sinks can receive the records even
   if you never query a snapshot. Review access and retention before enabling it.
3. Add **Get Job Provenance** where you need a snapshot. Bind **Record** to
   a String variable. For an optional comparison, pass the contents of a
   [Super CLI SBOM](https://github.com/marius-bughiu/super-activities/blob/main/docs/project-sbom.md)
   to **Expected SBOM**. A file listed as removed may simply be unused at this point.

Inspect `data.job.package.signature` before relying on a package hash. When the
archive is unavailable, the collector cannot determine whether it was signed.
The inventory omits platform assemblies and does not establish that every
observed assembly ran in this job. Avoid logging the snapshot as plain text.

See [record examples and limitations](https://github.com/marius-bughiu/super-activities/blob/main/docs/job-provenance.md),
[security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md).
The activity reference is included at `content/docs/overview.md` in the package.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Audit.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

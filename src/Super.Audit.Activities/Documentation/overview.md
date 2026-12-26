Use **Get Job Provenance** to read the package and assemblies observed
during a job. Bind **Record** to a String variable. Supply **Expected SBOM**
to compare the loaded assemblies with an approved Super CLI inventory.

Use **Write AI Audit Record** after a call to a model, a tool or an agent. It
records the job, the step, the model, the result and an approval, with keyed
hashes in place of the prompt and the answer. The project setting **AI text
previews** adds a short redacted part of both. The records can serve as evidence
for a review. They are no compliance claim. The
[AI audit guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-audit-records.md)
explains the setup.

The operator of a machine can turn on a signed **audit trail** of each job. A
workflow needs no activity for it except **Super Initialize**. See the
[audit trail guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-trail.md).

Use **Seal Evidence** after a control, such as a reconciliation or an approval, to
record keyed hashes of its inputs and outputs in that trail. **Attach Evidence File**
stores a copy of a report or a screenshot next to it and records its SHA-256. See
the [evidence guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-evidence.md).

For Windows and cross-platform projects, install **M.Super.Audit.Activities**
as a direct dependency and run **Super Initialize** first. A self-hosted
workflow can register `JobProvenanceExtension` with `UseSuperExtensions`.
Which package details are available depends on the host and its local cache.
Verify the record on your target Robot before relying on it for an audit.

See the [job provenance guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/job-provenance.md)
for the record format and limits.

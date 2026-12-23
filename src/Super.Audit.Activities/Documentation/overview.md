Use **Get Job Provenance** to read the package and assemblies observed
during a job. Bind **Record** to a String variable. Supply **Expected SBOM**
to compare the loaded assemblies with an approved Super CLI inventory.

For Windows and cross-platform projects, install **M.Super.Audit.Activities**
as a direct dependency and run **Super Initialize** first. A self-hosted
workflow can register `JobProvenanceExtension` with `UseSuperExtensions`.
Which package details are available depends on the host and its local cache.
Verify the record on your target Robot before relying on it for an audit.

See the [job provenance guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/job-provenance.md)
for the record format and limits.

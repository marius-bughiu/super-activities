## Placement

Place **Super Initialize** first in each XAML entry point and test case
for **SUPER-001**. Place **Attach Evidence File** after the step that has written and
closed the report, the screenshot or the export.

The file goes only to the storage of the signed audit trail, which the operator
of the machine turns on. While it is off, the step does not open the file,
**Attached** is false and the log has `SUPER-D058`.

## What is stored

The storage gets a complete, unchanged copy of up to 4 GiB. The record in the chain
has its SHA-256, its size, the name of the original file without its folder, and
**Label**, **Control ID** and **Content type**. The original file stays where it is.

With a retention policy nobody can delete the copy before its time. Do not attach
a file with personal data that the control does not need.

## If something fails

A file that does not exist, that cannot be read or that is too large is an exception.

If the trail cannot take the file or its record, for example on a full disk,
**Attached** is false and the job goes on. Turn on **Require record** to fail with
`InvalidOperationException` instead.

If the storage does not answer, **Attached** is true and the log has `SUPER-D059`.
The copy waits on the machine for the next run. The step waits up to two minutes for
the storage. The operator can change that with
`SUPER_AUDIT_TRAIL_EVIDENCE_SECONDS`.

`super audit verify` compares each stored file with its record. See the
[evidence guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-evidence.md).

## Minimal XAML

```xml
<audit:AttachEvidenceFile FilePath="Output/report.pdf" Label="Signed approval" ControlId="FIN-012"
    xmlns:audit="clr-namespace:Super.Audit.Activities;assembly=Super.Audit.Activities" />
```

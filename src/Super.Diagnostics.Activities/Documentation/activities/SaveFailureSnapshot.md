## Placement

For **SUPER-001**, start each XAML entry point and test case with
**Super Initialize**. If using **Load Configuration**, place it immediately
before the initializer in the same Sequence. Select **Run lifecycle** and
**Activity faults** under **Additional events** on the initializer.

Place **Save Failure Snapshot** at the start of **Catch**, before retrying
or rethrowing. Bind **Failure** to the caught exception so the recorder can
match it to a tracked fault, especially when parallel branches can fail.
Unhandled failures already trigger an automatic save when snapshots are
enabled.

## Enable local files

Before starting the job, set `SUPER_FAILURE_SNAPSHOT=true` and set
`SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY` to an absolute, private local
directory writable by the Robot. This enables in-memory history and JSON
snapshots independently of the flight recorder targets. Each successful
write triggers cleanup with default limits of 10 files and 7 days.

Only machine configuration and Robot environment settings can authorize
snapshots. In machine configuration, prefix each key below with
`Super.Diagnostics.FailureSnapshot.` to configure the contents.

- `IncludeMessages` and `IncludeStack` default to true. Set either to false
  to omit exception messages or stack frames. The recorder applies the
  workflow's redaction rules before saving.
- `VariableNames` defaults to empty. To include selected values, list up to
  32 comma-separated, case-sensitive names and bind **Variables** to a
  dictionary with matching keys. Pass only approved values.
- `IncludeScreenshotReference` defaults to false. When enabled, bind
  **Screenshot reference** to a bare file name such as `step_42.png`.
  Use ASCII letters, digits, hyphens or underscores followed by
  `.png` or `.jpg`. Keep the name within 128 characters. The activity
  neither captures nor copies the image.

## Check the result

When **Saved** is true, **File path** identifies the local
`super-failure-*.json` file and **JSON** contains the document. Check
`sourceStatus` for missing or suppressed fault details. History can still
be available when the host could not identify the source.

When recording is inactive, the tracked fault was already saved or a write
failed, **Saved** is false and both string outputs are empty. Preserve the
original exception in the workflow's error handling. Keep the document
and path out of logs.

## Minimal XAML

This requests a snapshot with all arguments unbound. Bind **Failure** and
**Saved** in a Catch block to identify the fault and check the result.

```xml
<diag:SaveFailureSnapshot
    xmlns:diag="clr-namespace:Super.Diagnostics.Activities;assembly=Super.Diagnostics.Activities" />
```

# M.Super.Diagnostics.Activities

## Unreleased

- **Set Capture Level** lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context, like the other activities of this package.
- Add an opt-in [flight recorder](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md)
  that keeps recent workflow activity transitions in memory and writes on
  unhandled failure. Choose the Robot log, local JSONL files or registered
  Super sinks.
- Add **Get Flight Recorder** to read the current snapshot and counts.
- Add **Flush Flight Recorder** to request a write without clearing the history.
- Add opt-in [failure snapshots](https://github.com/marius-bughiu/super-activities/blob/main/docs/failure-snapshot.md)
  for unhandled failures. Each local JSON file combines recent transitions,
  runtime details and available activity and exception information.
- Add **Save Failure Snapshot** for Catch blocks. It returns the local path,
  JSON and save status. The [REFramework example](https://github.com/marius-bughiu/super-activities/tree/main/samples/reframework-failure)
  includes an optional storage bucket upload.
- Add **Set Capture Level** to change how much Super records about the steps in its body.
  See [capture levels](https://github.com/marius-bughiu/super-activities/blob/main/docs/capture-level.md) for the order of precedence.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

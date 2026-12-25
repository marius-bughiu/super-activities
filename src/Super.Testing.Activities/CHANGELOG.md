# M.Super.Testing.Activities

## Unreleased

- **Diff Data Tables** compares two tables by key columns and names each different cell, row and column.
- **Verify Snapshot** compares text or JSON with a golden file in the project and returns a readable diff. A project
  setting updates the files in runs that Studio starts.
- **Inject Fault** throws an exception inside a Super Scope. It does nothing unless the project setting **Test profile** is on.
- **Check Activity Runs** checks how often and in which order steps ran, from the JSON of Get Flight Recorder.
  .NET code can call `ActivityRecording.Parse`.
- Each activity lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Testing.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/testing-activities.md) for the rules and the setup.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

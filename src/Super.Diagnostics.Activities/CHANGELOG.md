# M.Super.Diagnostics.Activities

## Unreleased

- The run summary names the operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md). A policy can limit messages,
  stack traces, arguments and the age of the files, and can require the summary.
- **Set Capture Level** lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context, like the other activities of this package.
- Add an opt-in [flight recorder](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md)
  that keeps recent workflow activity transitions in memory and writes on
  unhandled failure. Choose the Robot log, local JSONL files or registered
  Super sinks.
- Add **Get Flight Recorder** to read the current snapshot and counts.
- Add **Flush Flight Recorder** to request a write without clearing the history.
- Keep the whole run while the project setting **Test profile** is on. A recording for a test counts steps that a
  capture level hides as dropped, and `complete` in the JSON tells whether it has the whole run.
  **Check Activity Runs** in M.Super.Testing.Activities reads it.
- Add opt-in [failure snapshots](https://github.com/marius-bughiu/super-activities/blob/main/docs/failure-snapshot.md)
  for unhandled failures. Each local JSON file combines recent transitions,
  runtime details and available activity and exception information.
- A project cannot turn off or change a flight recorder or failure snapshots that the
  [operator turned on](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md#choose-a-target-and-limits).
- Add **Save Failure Snapshot** for Catch blocks. It returns the local path,
  JSON and save status. The [REFramework example](https://github.com/marius-bughiu/super-activities/tree/main/samples/reframework-failure)
  includes an optional storage bucket upload.
- Add the [run summary](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-summary.md). At the end of a run every sink
  that accepts records receives one `job.summary` record with exact activity counts, the slowest
  activities, exceptions by type, transactions by status and delivery counters. **It is on by
  default.** Set `Super.Diagnostics.RunSummary.Enabled` to `false` to turn it off.
- The run summary has the [AI usage](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) of the run if M.Super.Governance.Activities is installed.
- Add **Get Run Summary** to read the counts so far as JSON or as a DataTable.
- Add **Set Capture Level** to change how much Super records about the steps in its body.
  See [capture levels](https://github.com/marius-bughiu/super-activities/blob/main/docs/capture-level.md) for the order of precedence.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Diagnostics.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

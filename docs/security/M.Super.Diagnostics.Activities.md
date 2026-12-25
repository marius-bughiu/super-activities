# M.Super.Diagnostics.Activities

Three features help you to find out what a job did and why it failed. The **run summary** counts activities and errors and is **on by
default**. The **flight recorder** keeps the last steps in memory, and the **failure snapshot** writes a report when the workflow
fails. These two are off by default.

## Destinations

None on its own. The run summary goes to the sinks in the project, such as
[Application Insights](M.Super.AppInsights.Activities.md#records-from-other-packages). With the target `Sinks`, a recording goes
there too. With the target `RobotLog`, a summary goes
to the Robot log, and from there to wherever the Robot sends its log.

## Data

| Feature | Content |
| --- | --- |
| Run summary | Job and workflow IDs, process name and version, counts of activities, transactions and errors, the names of the slowest activities, and exception types. Filtered exception messages only with `SUPER_DIAGNOSTICS_RUN_SUMMARY_INCLUDE_MESSAGES=true`. |
| Flight recorder | Job, workflow and trace IDs, and the last 100 starts and ends of steps with name, class, ID, state, time and duration. Argument values only with its own **CaptureArguments** setting. |
| Summary in the Robot log | The last steps in up to 4,000 bytes |
| Failure snapshot | Process name and version, runtime versions, the path to the failed activity, exception types, **exception messages** and method names, the flight recording, and the variables that the operator lists |

Exception messages are on by default and can contain customer data. Set
`SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_INCLUDE_MESSAGES=false` to leave them out. A snapshot can name a screenshot, which needs its
own setting. It never contains the image. All text passes the [redaction rules](../telemetry-capture.md), which can
miss personal data.

## Local files

`super-flight-*.jsonl` with the target `File`, and `super-failure-*.json`. Both need a directory that the operator
chooses. See [flight recorder](local-artifacts.md#flight-recorder) and [failure snapshots](local-artifacts.md#failure-snapshots)
for location, retention and removal.

## Secrets

None.

## Permissions

The account that runs the job creates, renames and deletes files in the chosen directory. Everyone else who can read this
directory can read the reports.

## Cryptography

None. The files are plain text. Use the encryption of the disk.

## When it fails

It fails open. An invalid setting turns the feature off for the run with the code `SUPER-D014`. If a file cannot be written,
the job continues and the log says so.

- `SUPER_FLIGHT_RECORDER=true` turns on the recorder and `SUPER_FAILURE_SNAPSHOT=true` the snapshots.
- `SUPER_DIAGNOSTICS_RUN_SUMMARY_ENABLED=false` turns off the run summary.
- A project can turn on the recorder. Only the environment and the [machine file](../machine-configuration.md) can
  choose a directory or turn on snapshots.
- **What the operator turned on, a project cannot turn off with a setting.** Then only the operator's values and the defaults count for the
  recorder. [`AProjectCannotTurnOffOrChangeTheRecorderOfTheOperator`](../../tests/Super.Diagnostics.Activities.Tests/FlightTargetTests.cs)
  checks this for the recorder and [`WorkflowInputsCannotTurnOffOrChangeOperatorSettings`](../../tests/Super.Diagnostics.Activities.Tests/FailureLifecycleTests.cs)
  for snapshots.
- A project can still leave out the package or **Super Initialize**, exclude activities, or save its own snapshot of the error. Use the
  reports to find errors, not as evidence. For evidence use the [audit trail](M.Super.Audit.Activities.md) and
  [keep projects from removing events](../security-events.md#keep-a-project-from-removing-events).

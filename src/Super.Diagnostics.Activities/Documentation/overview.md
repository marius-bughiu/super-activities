Install **M.Super.Diagnostics.Activities** directly in a Windows or
cross-platform project. On **Super Initialize**, select **Run lifecycle**
and **Activity faults** under **Additional events**. Failure snapshots and the
flight recorder are off by default. Set the Robot environment before starting the job.

## Failure snapshots

Set `SUPER_FAILURE_SNAPSHOT=true` and set
`SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY` to an absolute, private local
directory. Unhandled failures trigger a JSON file with recent transitions
and available activity, exception and runtime details. Use **Save Failure
Snapshot** in **Catch** to save a handled failure and obtain the file path.
This option enables in-memory history on its own.

## Flight recorder

Set `SUPER_FLIGHT_RECORDER=true` to enable flight recorder targets.
The recorder keeps up to 100 transitions within 256 KiB by default.
An unhandled workflow fault triggers a write to the configured targets.
The default target sends a short summary to the Robot log. In a Catch block,
use **Get Flight Recorder** to inspect the history or **Flush Flight Recorder**
to request a write even when the workflow can recover.

## Run summary

At the end of each run Super sends one record with activity counts, the slowest
activities, exceptions by type, queue transactions by status and its delivery
counters to every destination that accepts records. The counts are exact even
if sampling removes the details. The summary is on by default. Set
`Super.Diagnostics.RunSummary.Enabled` to `false` to turn it off. Use **Get Run
Summary** to read the counts in the workflow as JSON or as a DataTable.

## Capture level

Use **Set Capture Level** to record more or less about the steps in its body. Set
`SUPER_EXTENSIONS_CAPTURE_LEVEL` to `Off`, `Summary`, `Errors`, `Span` or
`Span+Arguments` to change a whole process on its next run. The process value
takes precedence over the scope. The scope takes precedence over activity rules.
A limit in the machine configuration caps the result.

## Protect diagnostic data

Argument capture is off by default. Failure snapshots can still contain
filtered messages, method names and job identifiers. Keep display names free
of sensitive data. The history lives in memory and can be lost on
reload or abrupt termination. Verify event delivery, permissions and the
selected targets on the intended Robot before relying on a recording.

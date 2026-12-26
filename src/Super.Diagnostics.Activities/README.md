![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Diagnostics.Activities

See which UiPath activities ran just before a workflow failed. Keep recent
transitions in memory with the flight recorder or save a local JSON file
with failure details and the recording. Both features are off by default. A run
summary counts what each job did and is on by default.

## Set up the workflow

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   and install this package directly in a Windows or cross-platform project.
   NuGet restores M.Super.Extensions.
2. Place **Super Initialize** first in the entry workflow. Under **Additional
   events**, select **Run lifecycle** and **Activity faults**.

## Save a failure snapshot

Set `SUPER_FAILURE_SNAPSHOT=true` and set
`SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY` to an absolute, private local
directory in the Robot environment before starting the job. An unhandled
failure triggers a `super-failure-*.json` file with recent transitions and
available exception, activity and runtime details. This mode works without
setting `SUPER_FLIGHT_RECORDER`.

For a handled failure, place **Save Failure Snapshot** in **Catch**. Bind
**Failure** to the caught exception. Check **Saved** before using **File path**
or **JSON**. The [REFramework example](https://github.com/marius-bughiu/super-activities/tree/main/samples/reframework-failure)
shows how to send a copy to an Orchestrator bucket on explicit request while
preserving the original failure.

Filtered messages and stack frames are enabled by default. Review the
[failure snapshot guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/failure-snapshot.md)
before using production data. Cleanup runs on writes and defaults to
10 files and 7 days.

## Use the flight recorder

Set `SUPER_FLIGHT_RECORDER=true` in the Robot process environment before
starting the job. In a test job, let a synthetic exception escape the
workflow. Look for `Flight recorder` in the Robot log. The default target
writes one short warning with recent states and display names when the host
supports logging.

The default limits are 100 transitions and 256 KiB. Starting and closing one
activity can use two entries. Successful runs and caught exceptions do not
trigger an automatic write.

Use **Get Flight Recorder** inside a Catch block. Check **Enabled** before
reading **JSON**. **Count** reports retained transitions and **Dropped**
reports how many the recorder discarded. Use **Flush Flight Recorder** to
send a snapshot to the selected targets. Both activities leave the history
available for later inspection.

## Get a summary of each run

At the end of a run every sink that accepts records receives one event with activity
counts, the slowest activities, exceptions by type, queue transactions by status and
the delivery counters of Super. Sampling does not change the counts. Use
**Get Run Summary** to read them earlier as JSON or as a DataTable, for example for
the mail at the end of a process. See the [run summary guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-summary.md)
for the fields and the settings.

## Change the capture level

Put steps in **Set Capture Level** to record more or less about them than about
the rest of the workflow. To change the level of a whole process without
publishing, set `SUPER_EXTENSIONS_CAPTURE_LEVEL` for the process or job, for
example to `Errors`. The robot's own log level and entries stay the same. See
[capture levels](https://github.com/marius-bughiu/super-activities/blob/main/docs/capture-level.md) for the order of precedence.

## Protect diagnostic data

Argument capture is off by default. Display names, workflow names and job
identifiers can still reveal private information. Review access and retention
before enabling the local JSONL file or registered Super sinks.

See the [flight recorder guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md)
for settings and limits. The package includes activity reference pages under
`content/docs`.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
are available on GitHub.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Diagnostics.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

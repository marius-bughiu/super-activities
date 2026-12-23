![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Diagnostics.Activities

See which UiPath activities ran just before a workflow failed. The flight
recorder keeps a bounded history in memory. It is off by default.

## Record a failure

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   and install this package directly in a Windows or cross-platform project.
   NuGet restores M.Super.Extensions.
2. Set `SUPER_FLIGHT_RECORDER=true` in the Robot process environment before
   starting the job.
3. Place **Super Initialize** first in the entry workflow. Under **Additional
   events**, select **Run lifecycle** and **Activity faults**.
4. In a test job, let a synthetic exception escape the workflow. Look for
   `Flight recorder` in the Robot log. The default target writes one short
   warning with recent states and display names when the host supports logging.

The default limits are 100 transitions and 256 KiB. Starting and closing one
activity can use two entries. Successful runs and caught exceptions do not
trigger an automatic write.

## Inspect a handled failure

Use **Get Flight Recorder** inside a Catch block. Check **Enabled** before
reading **JSON**. **Count** reports retained transitions and **Dropped**
reports how many the recorder discarded. Use **Flush Flight Recorder** to
send a snapshot to the selected targets. Both activities leave the history
available for later inspection.

Argument capture is off by default. Display names, workflow names and job
identifiers can still reveal private information. Review access and retention
before enabling the local JSONL file or registered Super sinks.

See the [flight recorder guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md)
for settings and limits. The package includes activity reference pages under
`content/docs`.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
are available on GitHub.

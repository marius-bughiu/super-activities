Install **M.Super.Diagnostics.Activities** directly in a Windows or
cross-platform project to inspect recent activity transitions. Recording is
off by default. Set `SUPER_FLIGHT_RECORDER=true` in the Robot process
environment before starting the job. On **Super Initialize**, select
**Run lifecycle** and **Activity faults** under **Additional events**.

The recorder keeps up to 100 transitions within 256 KiB by default.
An unhandled workflow fault triggers a write to the configured targets.
The default target sends a short summary to the Robot log. In a Catch block,
use **Get Flight Recorder** to inspect the history or **Flush Flight Recorder**
to request a write even when the workflow can recover.

Argument capture is off by default. Keep display names free of sensitive
data and protect snapshots. The history lives in memory and can be lost on
reload or abrupt termination. Verify event delivery, permissions and the
selected targets on the intended Robot before relying on a recording.

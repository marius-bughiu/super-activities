## Placement

For **SUPER-001**, start each XAML entry point and test case with
**Super Initialize**. If using **Load Configuration**, place it immediately
before the initializer in the same Sequence. Set `SUPER_FLIGHT_RECORDER=true`
before the job starts and select **Run lifecycle** and **Activity faults**
under **Additional events** on the initializer.

Use **Flush Flight Recorder** in a Catch block to record a handled failure
before retrying. It also works during a successful run. Each call requests
a new write and leaves the history intact. A later unhandled fault can
trigger another write.

## Choose destinations

Set `Super.Diagnostics.FlightRecorder.Targets` before initialization. Use a
comma-separated list to select more than one target.

- `RobotLog` is the default. It writes one short warning with recent states
  and display names. It omits argument values.
- `File` writes one JSONL file per snapshot. Set
  `Super.Diagnostics.FlightRecorder.Directory` through machine configuration
  or `SUPER_DIAGNOSTICS_FLIGHT_RECORDER_DIRECTORY` in the process environment.
  Use an absolute local path to a private, dedicated directory.
- `Sinks` offers a record to compatible registered Super sinks. Check each
  sink's configuration and delivery status separately.

Bind **Written** to a Boolean variable to check whether at least one target
accepted a write or enqueue request. It can be true even if another target
failed or delivery is still pending. It is false when the recorder is
inactive or no target accepted the request.

## Minimal XAML

This requests a write even with **Written** unbound.

```xml
<diag:FlushFlightRecorder
    xmlns:diag="clr-namespace:Super.Diagnostics.Activities;assembly=Super.Diagnostics.Activities" />
```

# M.Super.Diagnostics.Activities

## Unreleased

- Add an opt-in [flight recorder](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md)
  that keeps recent workflow activity transitions in memory and writes on
  unhandled failure. Choose the Robot log, local JSONL files or registered
  Super sinks.
- Add **Get Flight Recorder** to read the current snapshot and counts.
- Add **Flush Flight Recorder** to request a write without clearing the history.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

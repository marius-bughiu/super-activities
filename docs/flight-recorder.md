# See the last steps of a failed workflow

Install **M.Super.Diagnostics.Activities** directly in the UiPath process.
The flight recorder keeps recent transitions in memory for one workflow
instance. It starts disabled. A successful run, including a handled exception,
produces no automatic recording. Normal Robot logs, Super startup messages,
diagnostics and other extensions keep their own settings.

For exception causes, a workflow path and a debugging walkthrough, see
[failure snapshots](failure-snapshot.md). That separate opt-in uses this same
history and can run without enabling the flight recorder's own targets.

## Set up the process once

1. Put **Super Initialize** first in the entry workflow. If you use
   [Load Configuration](configuration-activities.md), place it immediately
   before the initializer. If you use an extension allow-list, include
   `Super.Diagnostics.Activities.FlightRecorderExtension`.
2. On **Super Initialize**, select **Run lifecycle** and **Activity faults**
   under **Additional events**. In XAML this is
   `AdditionalEvents="Lifecycle, Faults"`. The host chooses its
   [tracking profile](workflow-events.md) before project discovery. An
   environment change cannot add missing events. Check for `SUPER-D010` if
   manual reads work but the failure report is missing.
3. Set `SUPER_FLIGHT_RECORDER=true` in the environment inherited by the
   executor before starting a job. Scope it to the process you are diagnosing.
   A machine-wide change can enable other projects. Leave the Robot log
   level at its normal setting if it includes warnings.
4. In a test deployment, let a synthetic exception escape a named step.
   Check for one warning containing `Flight recorder`. Catch the exception
   on a second run and confirm that there is no automatic recording. Remove
   the variable after diagnosis unless a lower-priority source enables it too.

This is separate from [UiPath Verbose logging](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/logging-levels).
Its 10,000-entry executor limit concerns Verbose entries sent to Orchestrator.
The recorder cannot recover earlier jobs, observe separate workflow instances
or guarantee a final event after a crash. A new host after unload starts with
empty history. No snapshots are persisted in the workflow by the recorder.
A variable holding the output of a read can itself be persisted.

## Choose a target and limits

Use the [shared settings resolver](configuration.md). Prefix logical keys with
`Super.Diagnostics.FlightRecorder.` and environment names with
`SUPER_DIAGNOSTICS_FLIGHT_RECORDER_`. Supply booleans as `true` or `false`.
Start a new job after changes.

| Key | Environment suffix | Default | Accepted values |
| --- | --- | --- | --- |
| Enabled | ENABLED | false | Boolean. The full name wins over `SUPER_FLIGHT_RECORDER`. |
| Targets | TARGETS | RobotLog | Comma-separated `RobotLog`, `File`, `Sinks` |
| Directory | DIRECTORY | unset | Absolute local path set by the environment or [machine file](machine-configuration.md). Required for File. |
| MaxTransitions | MAX_TRANSITIONS | 100 | 1–100,000 transitions, counting start and finish separately |
| MaxBytes | MAX_BYTES | 262144 | 4096–8388608 bytes |
| CaptureArguments | CAPTURE_ARGUMENTS | false | Boolean. Review the capture policy first. |
| MaxFiles | MAX_FILES | 10 | 1–10,000 files per directory |
| RetentionDays | RETENTION_DAYS | 7 | 1–3650 days, checked after a write |

For example, set these values in an executor's environment to keep up to
five local snapshots for two days. Prepare the directory and access controls
as described in the [local file inventory](security/local-artifacts.md).

```text
SUPER_FLIGHT_RECORDER=true
SUPER_DIAGNOSTICS_FLIGHT_RECORDER_TARGETS=RobotLog,File
SUPER_DIAGNOSTICS_FLIGHT_RECORDER_DIRECTORY=C:\ProgramData\SuperActivities\Flight\Orders
SUPER_DIAGNOSTICS_FLIGHT_RECORDER_MAX_FILES=5
SUPER_DIAGNOSTICS_FLIGHT_RECORDER_RETENTION_DAYS=2
```

**If the operator enables the recorder, project settings and workflow inputs do not count.** An operator is
whoever sets the environment or the [machine file](machine-configuration.md). Super then uses only the
operator's values and the defaults in the table, so a project can neither turn the recorder off nor change
where it writes. If the operator says nothing, a project can enable the recorder and choose everything except
**Directory**.

An invalid option disables the recorder for that activation. Check
`SUPER-D014` and the global disable settings. A failing target cannot change
the workflow outcome or prevent an attempt at the next target.

- **RobotLog** requests one warning of at most 4,000 UTF-8 bytes before host
  formatting. It includes the workflow ID, reason, counts and as many recent
  state and display-name pairs as fit. It omits arguments. This is a package
  limit. The host can filter or truncate the entry.
- **File** writes one compact JSON object plus a newline per JSONL file.
  Publication and pruning are synchronous. Use a fast, private local volume.
- **Sinks** submits one `io.github.marius_bughiu.super.diagnostics.flight`
  event with a `Record` JSON string and correlation fields to each active
  `IRunRecordSink`. The event bypasses activity sampling. A policy that
  withholds `Record` prevents submission. Queues and downstream size limits
  can drop or truncate it. Use File for a complete local copy. The package
  adds no independent network destination.

## Inspect a Catch block

In an REFramework exception handler, call **Get Flight Recorder** before
logging the exception or running recovery steps. Bind **Enabled** to a Boolean,
**JSON** to a String, **Count** to an Int32 and **Dropped** to an Int64. When
inactive, these return false, an empty string and two zeros. A read never
publishes or clears the history. Review and minimize the contents before
copying them into an access-controlled ticket.

**Flush Flight Recorder** publishes the current history even if the workflow
will recover. **Written** means at least one target accepted a request.
It cannot confirm delivery. Legacy sinks indicate acceptance by returning
normally from `EnqueueRecord`. Implement `TryEnqueueRecord` to report rejection.
Each manual flush is independent. A later unhandled fault still triggers one
automatic publication. A faulted completion is the fallback if the host omitted
the source callback. Explicit termination and cancellation alone do not count.

## Read the record

Validate each object against the [version 1.0.0 JSON schema](telemetry/flight-recorder/1.0.0.schema.json).
Use the last transition to locate the fault. The recorder appends a fault
source marker when unwinding would otherwise hide an eligible source.
Unmapped sources and steps set to **Off** or **Summary** are omitted.
The marker can repeat
an earlier activity ID. The marker has no captured values or measured duration.
`workflowFile` is the base name when supplied by the host. `idRef` depends on
retained designer metadata. Either location is null if filtering or clipping
would change it. `durationMs` is null without a matching start.
Tracking delivery can lag execution. A read reflects records already delivered.

The ring reserves 512 bytes for the envelope and four bytes per transition
for framing. Oldest entries leave first when either limit is reached.
`dropped` counts evictions, records that could not fit and transitions removed
[because of a new credential](#keep-values-private). Oversized records
can retain a shorter identity with no arguments. A transition marked
`reduced` lost detail. The limit covers retained data and the compact
UTF-8 snapshot. Serialization, returned strings, sink queues and workflow
objects take additional memory.

Automatic history follows the [capture level](capture-level.md) of each activity. Use **Set Capture Level**
to keep a long loop from pushing out earlier steps.

## Keep values private

Start with capture off. Even then, display names, type names, file names and
identifiers can disclose business data. Keep them free of secrets. With
capture enabled, use [allow-list rules](activity-rules.md) and review
[what can leave a workflow](telemetry-capture.md). Capture is shared with
other applicable extensions. The recorder stores at most 32 eligible argument
strings per transition, each capped at 512 UTF-16 code units. It requests
no variables, exception messages or stacks. Private and excluded activities
keep their identity and state but no argument values. A title can still be
sensitive. Check [Studio's Private setting](https://docs.uipath.com/studio/standalone/latest/user-guide/protecting-sensitive-information)
and configure exclusions on targets where that checkbox is unavailable.
Explicit logging and manual exports remain the workflow author's responsibility.

Read credentials before the steps that use them. When the run learns a new
secret, the recorder checks the older transitions before its next append, read
or export. It removes a transition if one of its names repeats the secret, and
only the arguments if one of them does. A clipped name or value could contain
just part of the secret, so it does not stay either. This cannot recall copies
already returned or published.

## Record a test

The project setting **Super Extensions > Test profile** is a second way to turn on the recorder. It keeps the whole
run in memory with limits of 10,000 transitions and 4 MiB and adds no target. Explicit limits
from the table above win. Argument values stay out unless **CaptureArguments** is on.
If the operator turned on the recorder as well, a failed test writes this whole recording to the operator's targets. To
keep it short, set **MaxTransitions** and **MaxBytes** in the machine file or turn the profile off there.

Read the recording with **Get Flight Recorder** and check it with
[Check Activity Runs](testing-activities.md#check-which-steps-ran). With this profile, `dropped` also counts transitions that a
capture level hides and those that came before **Super Initialize** and did not fit into its buffer of 256 records.
The recorder's own activities are in the recording too.

`complete` is true only if the recorder has this profile, saw the start of the workflow, lost nothing and kept each display
name and designer ID in full. It has room for 256 and 128 characters. In a transition that is too large for **MaxBytes**
only 64 of each fit. It is false if a host tracks only a part of the workflow, and always false for an ordinary
recorder. There, a `dropped` value of zero says nothing about hidden steps.

Every run with the profile logs a warning with code `SUPER-D023`. Only Project Settings can turn it on. Turn it off
[before you publish](testing-activities.md#turn-on-the-test-profile).

## Collect test evidence in a host

Register a test profile before invoking the workflow. It calls your callback
on completion, including success, without using the production targets.

```csharp
using Super.Diagnostics.Activities;
using Super.Extensions;
using System.Activities;

string? report = null;
var recorder = FlightRecorderExtension.CreateTestProfile(
    json => report = json, maxTransitions: 1000, maxBytes: 262144);
new WorkflowInvoker(root).UseSuperExtensions(root, [recorder]).Invoke();
```

The callback is synchronous. Keep it short and check `complete` before making
whole-run assertions. A test host needs both its own argument opt-in and
`captureArguments: true` on the test profile to collect values. An activity
can reuse the same buffer via `FlightRecorderExtension.GetSnapshot(context)`.
It returns a detached `FlightSnapshot` or null when inactive.

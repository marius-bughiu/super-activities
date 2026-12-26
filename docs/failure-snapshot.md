# Diagnose a workflow failure from a local snapshot

A failure snapshot is one JSON file with the observed activity path, filtered
exception chain, job and workflow identifiers, environment and recent
[flight recorder](flight-recorder.md) transitions. The recorder starts off.
The default snapshot destination is **none**. Enable it only on an executor
whose operators can protect the reports.

## Try it with a synthetic error

1. Install **M.Super.Diagnostics.Activities** directly in the process. Include
   `Super.Diagnostics.Activities.FlightRecorderExtension` if the project uses
   an extension allow-list. The [REFramework example](../samples/reframework-failure/README.md)
   also needs UiPath.System.Activities.
2. Select **Run lifecycle** and **Activity faults** under **Additional events**
   on the first **Super Initialize**. The host chooses this profile before
   extension discovery. Missing subscriptions can produce `SUPER-D010`.
3. Create a private directory on a local disk. Give the executor access to
   write and remove files. See [retention and permissions](security/local-artifacts.md#failure-snapshots).
4. Set the following in the executor's environment before starting the job.
   Use your own path. For example, a Windows test job could use these values.

```text
SUPER_FAILURE_SNAPSHOT=true
SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY=C:\ProgramData\SuperActivities\Failures\Orders
```

5. Run the example with upload off. It saves in Catch and rethrows the original
   exception. Expect the job to fail. Look for a warning containing
   `Failure snapshot`, a file name and the workflow ID. The warning omits
   the directory and exception text. If logging is unavailable, inspect the
   directory directly. Check for `SUPER-D014` on a failed write.

An unhandled fault saves automatically. A faulted completion supplies a fallback
if the source notification never arrived. A successful run, explicit termination,
cancellation or handled fault alone creates no snapshot. Abrupt termination can
prevent the callbacks. The recorder observes only this workflow instance.
Independent invoked jobs and reloaded hosts have separate histories.

## Save from a Catch handler

Use **Save Failure Snapshot** near the beginning of Catch. Bind **Failure** to
the caught exception. This matches the actual pending propagation even if
multiple handlers are active. A single pending fault can be inferred when
the input is absent. An ambiguous or unrelated exception yields an unavailable
source. The activity never extracts arbitrary exception details from the input.

**Saved** confirms local publication. Check it before using **File path** or
**JSON**. Disabled, failed and duplicate saves return false and empty strings.
A successful manual save suppresses a duplicate automatic save for the same
rethrow. A new failure can produce a new snapshot. The handler retains control
of retry and rethrow behavior. Rebinding the workflow configuration clears
earlier fault details and history but keeps the record of a successful save
for that fault. A file can be pruned before a later retry.

The [sample](../samples/reframework-failure/Main.xaml) uses an inner Try Catch
to preserve the original error. Its optional [Upload Storage File](https://docs.uipath.com/activities/other/latest/workflow/upload-storage-file)
branch sends a copy only when requested. The Robot needs **Storage Buckets.View**,
**Storage Files.Create** and **Folders.View** for the selected folder and bucket.
Use a dedicated bucket and review its access, region and deletion policy first.
The Diagnostics package itself makes no upload.

## Configure the operator policy

Prefix the keys below with `Super.Diagnostics.FailureSnapshot.` in the
[machine file](machine-configuration.md). Alternatively use uppercase
`SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_` plus the suffix. The environment
wins. Project settings and workflow inputs cannot authorize writes or
supply these controls, and they cannot turn off what the operator turned on. Super
ignores them. An invalid value of the operator disables snapshots. The
[global disable](configuration.md) still applies.

| Key | Suffix | Default | Effect |
| --- | --- | --- | --- |
| Enabled | ENABLED | false | Full name takes precedence over `SUPER_FAILURE_SNAPSHOT`. |
| Directory | DIRECTORY | unset | Required absolute local directory. |
| MaxFiles | MAX_FILES | 10 | Keep 1–10,000 files per directory. |
| RetentionDays | RETENTION_DAYS | 7 | Expire after 1–3650 days, checked on writes. |
| IncludeMessages | INCLUDE_MESSAGES | true | Allow filtered exception messages for eligible sources. |
| IncludeStack | INCLUDE_STACK | true | Include up to 32 declaring type and method names per cause. |
| VariableNames | VARIABLE_NAMES | empty | Up to 32 comma-separated, case-sensitive names eligible for manual inclusion. |
| IncludeScreenshotReference | INCLUDE_SCREENSHOT_REFERENCE | false | Permit an existing, approved image file name. |

Enabling snapshots starts the shared in-memory recorder. Its
[transition and byte limits](flight-recorder.md#choose-a-target-and-limits)
apply independently of the snapshot's 16 MiB file limit. Leave
`SUPER_FLIGHT_RECORDER` off to avoid additional flight files, summaries
or sink submissions. Both features can run together.

### Minimize what you collect

- Keep **Capture arguments** off. When enabled on the recorder, the report
  can reuse arguments still present for the failing instance. It cannot
  recover evicted values. With failure details active, all listeners skip
  exception-valued arguments and redact exceptions inside structured values.
  Review [capture rules](telemetry-capture.md).
- Do not use secrets in display names, exception messages or filenames.
  Filtering cannot reliably recognize free-form data. Turn off messages and
  stack frames where these labels are sensitive. Private and excluded sources
  suppress message text, stacks and arguments for themselves and their
  descendants in this workflow. Wrapping a private exception
  in another exception does not restore its details in the chain. Messages
  copied into a new string still require care. [Capture levels](capture-level.md) Off and Summary
  omit the individual source. No exception Data, file paths from stack frames,
  line numbers or original exception objects are serialized.
- Read credentials early. If Catch reads a new secret, Super removes it from
  the details of the fault, and the recorder [checks earlier transitions](flight-recorder.md#keep-values-private).
  Details that were already shortened could contain a part of the secret. Then
  `sourceStatus` is `unavailable`, the path and exception lists are empty and
  `truncated` is true.
  A successful manual save still suppresses a duplicate on rethrow. Earlier
  exports and copies already returned to a workflow cannot be recalled.
- For **Variables**, pass a dictionary of deliberately selected named scalar
  values. No runtime variable query runs. Names must pass both the operator
  list and the run's [property policy](redaction-policy.md). Use strings,
  booleans, numbers, dates, times or GUIDs. Credential objects, SecureString,
  exceptions and arbitrary objects are omitted. An oversized input of more
  than 256 entries is withheld in full. Retained strings are capped at 512
  UTF-16 code units.
- **Screenshot reference** permits a bare `.png` or `.jpg` name up to 128
  characters with ASCII letters, numbers, underscores and hyphens in the stem.
  The activity never reads, captures or copies an image. A reference does
  not establish that the image exists.
- Treat files, workflow output variables and any tickets as sensitive.
  Never execute a command taken from a report. Review the project revision
  and confirm any identifiers against trusted XAML.

## Read the report and set a breakpoint

Validate the whole object against the [version 1.0.0 schema](telemetry/failure-snapshot/1.0.0.schema.json).
The embedded `flightRecorder` uses its own [schema](telemetry/flight-recorder/1.0.0.schema.json).
Check `truncated` for lost details and `flightRecorder.dropped` for evictions.
Use `jobId` when present to find the corresponding job. The host can omit it.

[`super trace failure`](trace-command.md) does the first two steps for a folder of snapshots.

1. Read `sourceStatus`, then inspect the last frame in `activityPath`.
   The path runs from the outer definition to the fault source. It contains
   up to 64 available definitions in the current workflow. A source
   `instanceId` identifies an execution. An ancestor definition ID alone
   cannot identify a loop iteration. This is not a trace across processes.
2. Match `workflowFile` to the same project revision. The executor supplies
   the workflow filename, which can be absent. Only the base name is retained.
   Confirm the relative path manually if subfolders share that name.
   `workflowFileUnavailable` and `idRefUnavailable` explain missing metadata.
   A masked, tokenized or shortened location is unavailable. Use only exact
   identifiers when setting breakpoints.
   Compilation can discard designer properties. With no ID, locate the step by
   type, display name and parents, then verify its `sap2010:WorkflowViewState.IdRef`
   in source. Never substitute the workflow instance GUID.
3. Inspect `exceptions`. The first entry is the reported exception. Each inner
   entry has a zero-based `parent` index. Up to eight causes are retained.
   Aggregate parent messages are omitted to avoid concatenating omitted causes.
   Stack entries contain [method names without source locations](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.stacktrace.-ctor?view=net-10.0).
   The environment fields follow the run's redaction policy. A missing Robot
   version means the executor build was unavailable or filtered out. Dropped
   OS and .NET descriptions use `[redacted]`. A filtered session is `unknown`.
   Session type reports [process interactivity](https://learn.microsoft.com/en-us/dotnet/api/system.environment.userinteractive?view=net-10.0)
   on Windows and is unknown elsewhere. It cannot determine the license type.
4. For the sample, confirm `Main.xaml` and `Throw_1` in the checked-out
   project and use the [UiPath CLI debugger](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-rpa-run-debug)
   in an authorized test environment. Keep upload disabled and use synthetic inputs.

```sh
uip rpa debug start --file-path ./Main.xaml --breakpoints 'workflowFile=Main.xaml,activityIdRef=Throw_1'
uip rpa debug state
```

Inspect the state at the breakpoint and compare the prior steps with the
recorded history. The signed-in debugger may require Studio or a compatible
headless executor. The package does not start a debug session automatically.

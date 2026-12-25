# How Super attaches to a workflow

Put **Super Initialize** first in each XAML entry point, or immediately after
[Load Configuration](configuration-activities.md) in the same Sequence. A workflow that another one
calls can also [attach by itself](#attach-without-super-initialize). The first attempt produces
one [startup diagnostic](diagnostics.md). On success, the `Super attached on` line
includes the path, extension inventory and known sinks. A successful attachment
can have an empty inventory. Verify event delivery separately.

After a retry, use [Get Super Status](../src/Super.Extensions/Documentation/activities/GetSuperStatus.md)
to read the latest `Attach.State` and `Attach.Path`. The `Attach` property is null
before the first attempt. Code can also inspect
`SuperExtensions.GetAttachStatus(workflowInstanceId)` for a recent attempt.

| Log field | Meaning | What to check |
| --- | --- | --- |
| `path=Provider` | An activity of a package that uses Super Extensions supplied a default workflow extension. | Expected with `binding=initial`, `binding=reload` or `binding=automatic`. |
| `path=Host` | The host supplied its own dispatcher through `UseSuperExtensions`. | Supply the desired extensions and capture setting on each new host. The host owns the instances it supplies. |
| `path=Reflection` | No usable registration was found. The compatibility hook joined a running workflow. | Look for `SUPER-D002` and record the runtime fingerprint. Early records may be missing and automatic recovery after unload is unavailable. |
| `path=Code` | [C# code](coded-workflows.md) started the run with `SuperCode.Begin`. | Expected for coded workflows. There is no persistence or reload. |

## Initial execution

Super Initialize and every other activity of a package that uses Super Extensions call
`AddDefaultExtensionProvider` during metadata preparation. CoreWF
[selects one provider per compatible type](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Hosting/WorkflowInstanceExtensionCollection.cs)
and [registers tracking participants before execution](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Hosting/WorkflowInstance.cs#L342-L415).
Using the concrete dispatcher lets unrelated host tracking participants coexist. The dispatcher
receives an instance proxy through `IWorkflowInstanceExtension`. At execution, Super Initialize
checks the instance ID and definition, discovers the project's extensions and binds settings.
Repeating it in the same execution does not register another dispatcher.

The default provider keeps the first 256 selected tracking records delivered before binding,
including the root's Executing record. It copies identity, state and timing. Early fault
records retain the exception type. No live activity instances, argument values, exception
messages or bookmark payloads enter the buffer. It replays in delivery order after discovery and logs
one overflow warning if it dropped records. A skipped initializer leaves this provider inactive.
Without any Super Initialize in the workflow the provider decides before the first record whether it may
attach. If not, it subscribes to nothing and stays idle.
An explicit host registration can already be observing the workflow before initialization.

The pinned runtime can [read arguments lazily](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Tracking/ActivityStateRecord.cs#L115-L125)
from a fresh activity state record built with the live activity identity. The
[tracking profile](workflow-events.md#tracking-profile) requests neither variables nor argument
values. Super reads arguments only after an extension opts in and replay finishes. See [capture rules](telemetry-capture.md).
Delivery time can differ from execution time. A callback cannot prevent the activity from running.

## Attach without Super Initialize

A workflow in another executor has its own workflow instance, so Super Initialize in the caller does not
cover it. Any activity of a package that uses Super Extensions is enough there. Examples are **Super Scope**,
**Track Event** and **Get Config Value**. The packages M.Super.Activities, M.Super.Json.Activities,
M.Super.Calendar.Activities and M.Super.Coordination.Activities do not use
Super Extensions, so their activities do not count. With only those, the workflow runs without tracking and logs
nothing about it.

An entry point of a published process still needs Super Initialize, also if another job starts it. The analyzer rule
[SUPER-001](governance.md) reports an Error without it, whatever arguments the workflow has. The rule stays
strict because such a process can also start without a caller, and then it would send nothing. If you want this, lower
the rule for that project.

**Project Settings → Super Extensions → Automatic attach** decides when this is allowed. The environment name
is `SUPER_EXTENSIONS_AUTOMATIC_ATTACH`.

| Value | A workflow with such an activity and no Super Initialize attaches |
| --- | --- |
| `Linked` (default) | Only if it declares the `String` argument `in_TraceParent` and the caller passes a valid [trace context](trace-context.md#start-an-isolated-or-separate-workflow) in it |
| `Always` | Every time |
| `Never` | Not at all |

- **Nobody gets telemetry by surprise.** A `TRACEPARENT` variable alone does not count as a request, because
  it can belong to the whole machine. `SUPER_DISABLED` turns everything off as usual.
- **A Super Initialize anywhere in the workflow decides alone**, even in a branch that never runs.
- **Settings.** The workflow uses the same [sources](configuration.md) as Super Initialize without inputs: the
  environment, the machine file and the project settings of the process that runs it. Nothing comes from the
  caller except the trace context. With **Load Configuration** in the workflow, Super attaches after
  that step has installed its settings, and not at all if the step fails. The loaded settings can turn the attach off
  but not on, because the runtime selects the events of a workflow before its first activity.
- **Separate from the workflow.** Super keeps the settings of such an attach apart from those that activities
  read. A missing exporter asset does not affect **Get OAuth Token** or **Get Config Value**, and the workflow can
  run Load Configuration [again after a resume](configuration-activities.md).
- **Super Scope.** Policies apply from the moment of the attach. Without one, or while Super waits for Load
  Configuration, a scope runs its steps without asking. If a policy must always apply, use Super Initialize.
- **Exporters.** The project that runs needs the exporter as a direct dependency, and its settings must turn
  it on.
- **Labels and additional events.** Robot, folder, tenant and organization labels stay empty. All
  [additional events](workflow-events.md) are available, because no property can select them.
- **Failure.** A failed automatic attach logs one warning and never fails the workflow, even if
  **Fail the job if Super can't attach** is on. Activities work as if nobody had asked for the attach. The startup
  line has `binding=automatic`.
- **Cost.** The attach happens when the root activity starts. The workflow waits for it as it does for Super
  Initialize. An unreadable or unknown value of the setting counts as `Never` and logs `SUPER-D004`.

Code can still call `SuperExtensions.AttachToCurrentWorkflow` in a workflow whose provider stays idle.
Your own activity takes part if its `CacheMetadata` calls `SuperExtensions.RegisterConfiguration`.

## Persistence

The dispatcher contributes a persistence participant. It saves a few plain values in the namespace
`urn:super:extensions:v1`:

| Name | Type | Content |
| --- | --- | --- |
| `Initialized` | Boolean | Super was attached during the run, for example by Super Initialize |
| `Segment` | Integer | Number of the part that saved the workflow, starting at 1 |
| `TraceParent` | Text | Trace ID and segment ID of that part |
| `CallerTraceParent` | Text | The caller's span, only if the job has one |
| `OpenSpans` | JSON text | IDs of each open activity and of the one around it, and the filtered name and kind of a [Start Span](custom-spans.md). Only if a destination takes spans |
| `AiUsage` | Text | Counts of the [AI calls](ai-usage.md) so far, only if there are any. Numbers, codes of units and currencies, and the names of the budgets that were reported. |

Workflows saved before their first successful initialization still need to execute Super Initialize. A
snapshot of an earlier version has only the first value. Its next part has the number 2 and no link.
A host that passes its own extensions to `UseSuperExtensions` saves the other values without `Initialized`,
and has to supply the extensions again for the next part. That part continues the trace, also if Super Initialize
runs only then. A part that nobody tracks keeps the values for the next one and does not count.
Buffered records, settings, labels, credentials, the caller's trace state and extension instances are never
written by Super. A [test](../tests/Super.Extensions.Tests/SegmentTests.cs) serializes a waiting instance and
checks the types of all saved objects. A variable of your workflow is saved as usual, even if it holds an
output of one of these activities.

### Segments

Each part between a load and the next unload is a **segment**. It continues the trace of the first one,
whatever trace the new host supplies. Its ID needs no shared state:

```text
segment ID = first 16 hex digits of SHA-256("<job key>/<workflow instance ID>/<segment number>")
```

Both GUIDs are lowercase with hyphens. The job key is empty if the executor reports none. The workflow
instance ID is part of the text because one job can run several workflow instances. `RunContext` has the
values as `Segment`, `SegmentId` and `PreviousSegmentId`, so an extension reads both ends in `OnResumed`.
[Exported traces](opentelemetry.md#suspended-jobs) use the ID for the job span. If a span or another system
already used an ID before the workflow was attached, that ID stays. A coded run has a random ID.

If a host loads the same saved state twice, both parts have the same number and the same ID. This can happen
after an executor stopped between two saves.

### Delivery before a save

CoreWF [reports a save or an unload](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/WorkflowApplication.cs#L2202-L2318)
before it calls the store. Super uses this moment as follows:

- **Persist.** Super releases pending [automatic events](volume-control.md) and waits for all sinks at the
  same time. The wait ends after two seconds or half of the time that the host allows for the save,
  whichever is shorter. A sink that did not answer does not delay the next save again. What is left stays in
  its queue and does not count as lost.
- **Unload.** Super asks the sinks to send and waits only after the store has accepted the state. Then it sends
  the job span of the segment, flushes and releases the extensions. The waits overlap, each within the
  sink's own flush timeout, and together they take at most half of the host's time for the save. A sink that
  has not answered gets no new time for later events.

If the store rejects the write, the original workflow can continue with its existing registry. With an
ambient transaction Super waits for its commit. Neither wait can fail the job. Reload starts fresh
selection counters.

### Load

On load, CoreWF [publishes saved values](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/WorkflowApplication.cs#L1809-L1837)
before the host resumes a bookmark. With the marker present, Super discovers extensions again
using the new host's services, settings and [job identity](run-context.md). Expect
`binding=reload` instead of `binding=initial`. The workflow keeps its instance ID and its trace.
A workflow that had attached by itself attaches again unless the new host has `Never`.

The [instance proxy](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Hosting/WorkflowInstanceProxy.cs)
has no public service lookup. Only the reload code reads `WorkflowInstanceProxy._instance`
and calls `WorkflowInstance.GetExtension<T>()` to resolve the current host's services.
An incompatible lookup leaves a failed status. If the executor is inaccessible, check the
[EventSource fallback](diagnostics.md). The project option to fail the job applies to the
activity itself. A failed automatic rebind allows the workflow to load and preserves the
marker for another attempt. If a Super Initialize runs later in the same part, it continues the trace. A workflow that had attached by itself has to read its setting first. If the lookup
fails there, it logs `SUPER-D003`, continues without extensions and has no new status.

## Verification

[Provider tests](../tests/Super.Extensions.Tests/WorkflowProviderTests.cs) compare the callback
sequence with and without a separate host participant that subscribes only to workflow instances.
[Persistence tests](../tests/Super.Extensions.Tests/WorkflowReloadTests.cs) cover synchronous and
asynchronous loads, failed service lookups and store failures.
[Segment tests](../tests/Super.Extensions.Tests/SegmentTests.cs) check the saved state and the waits.
[Automatic attach tests](../tests/Super.Extensions.Tests/AutomaticAttachTests.cs) cover each value of the
setting. [Process tests](../tests/Super.Extensions.Tests/SeparateProcessTests.cs) start a child workflow and
resume a saved one in a new .NET process. No Robot starts these processes. The
[XAML test](../tests/Super.AppInsights.Activities.Tests/WorkflowGoldenTests.cs) switches between
two Robot test doubles and local HTTP receivers. For live checks use the
[Robot matrix](robot-compatibility.md#live-robot-matrix) and the
[checks across executors](robot-compatibility.md#coverage-across-executors).

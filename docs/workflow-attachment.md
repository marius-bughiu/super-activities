# How Super attaches to a workflow

Put **Super Initialize** first in each XAML entry point, or immediately after
[Load Configuration](configuration-activities.md) in the same Sequence. The first attempt produces
one [startup diagnostic](diagnostics.md). On success, the `Super attached on` line
includes the path, extension inventory and known sinks. A successful attachment
can have an empty inventory. Verify event delivery separately.

After a retry, use [Get Super Status](../src/Super.Extensions/Documentation/activities/GetSuperStatus.md)
to read the latest `Attach.State` and `Attach.Path`. The `Attach` property is null
before the first attempt. Code can also inspect
`SuperExtensions.GetAttachStatus(workflowInstanceId)` for a recent attempt.

| Log field | Meaning | What to check |
| --- | --- | --- |
| `path=Provider` | Super Initialize supplied a default workflow extension. | Expected on initial execution and after reload. |
| `path=Host` | The host supplied its own dispatcher through `UseSuperExtensions`. | Supply the desired extensions and capture setting on each new host. The host owns the instances it supplies. |
| `path=Reflection` | No usable registration was found. The compatibility hook joined a running workflow. | Look for `SUPER-D002` and record the runtime fingerprint. Early records may be missing and automatic recovery after unload is unavailable. |
| `path=Code` | [C# code](coded-workflows.md) started the run with `SuperCode.Begin`. | Expected for coded workflows. There is no persistence or reload. |

## Initial execution

Super Initialize calls `AddDefaultExtensionProvider` during metadata preparation. CoreWF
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
An explicit host registration can already be observing the workflow before initialization.

The pinned runtime can [read arguments lazily](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Tracking/ActivityStateRecord.cs#L115-L125)
from a fresh activity state record built with the live activity identity. The
[tracking profile](workflow-events.md#tracking-profile) requests neither variables nor argument
values. Super reads arguments only after an extension opts in and replay finishes. See [capture rules](telemetry-capture.md).
Delivery time can differ from execution time. A callback cannot prevent the activity from running.

## Persistence

The dispatcher contributes a persistence participant. Its only saved value is a Boolean
`{urn:super:extensions:v1}Initialized` marker. Workflows saved before their first successful
initialization, including older snapshots without the marker, still need to execute Super Initialize.
Buffered records, settings, labels, job IDs and extension instances are never written by Super.
Persistence and unload records release pending [automatic events](volume-control.md)
to the sink queues within the configured limits. Reload starts fresh selection counters.

CoreWF [tracks unload before saving the workflow](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/WorkflowApplication.cs#L2202-L2318).
Super waits for the store write and any ambient transaction commit before disposing discovered
extensions on unload. If the store rejects the write, the original workflow can continue with
its existing registry. Pending App Insights telemetry gets the usual bounded flush on disposal.

On load, CoreWF [publishes saved values](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/WorkflowApplication.cs#L1809-L1837)
before the host resumes a bookmark. With the marker present, Super discovers extensions again
using the new host's services, settings and [job identity](run-context.md). Expect
`binding=reload` instead of `binding=initial`. The workflow keeps its instance ID. A new job
can have a different trace ID.

The [instance proxy](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Hosting/WorkflowInstanceProxy.cs)
has no public service lookup. Only the reload code reads `WorkflowInstanceProxy._instance`
and calls `WorkflowInstance.GetExtension<T>()` to resolve the current host's services.
An incompatible lookup leaves a failed status. If the executor is inaccessible, check the
[EventSource fallback](diagnostics.md). The project option to fail the job applies to the
activity itself. A failed automatic rebind allows the workflow to load and preserves the
marker for another attempt.

## Verification

[Provider tests](../tests/Super.Extensions.Tests/WorkflowProviderTests.cs) compare the callback
sequence with and without a separate host participant that subscribes only to workflow instances.
[Persistence tests](../tests/Super.Extensions.Tests/WorkflowReloadTests.cs) cover synchronous and
asynchronous loads, failed service lookups and store failures. The
[XAML test](../tests/Super.AppInsights.Activities.Tests/WorkflowGoldenTests.cs) switches between
two Robot test doubles and local HTTP receivers. For live checks use the
[Robot matrix](robot-compatibility.md#live-robot-matrix).

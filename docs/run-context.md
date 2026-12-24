# Workflow and job identity

Read `context.Run` in an extension's start or completion callback. Inside an activity, call
`SuperExtensions.ContextForRun(context)`. It returns null until the dispatcher is ready.
C# code reads `SuperCode.Run?.Context` in a [coded run](coded-workflows.md).
Keep the identity snapshot if you need it later. Never cache an ActivityContext.
`context.Run.Volume` exposes live [automatic activity counters](volume-control.md)
shared by the dispatcher's sinks. They can change after the callback returns.

```csharp
public void OnActivityClosed(ExtensionExecutionContext context)
{
    RunContext run = context.Run;
    if (!context.Settings.ShouldEmit(context.State)) return;
    // Choose the minimum fields that this destination needs.
    RecordCompletion(run.WorkflowInstanceId, run.TraceId, context.State);
}
```

Here `RecordCompletion` is the extension's own recorder. **The new fields are available to
extensions.** The bundled App Insights client puts the process name, the process version and the
machine name on [every item](app-insights-transactions.md#fields-on-every-item), and the job key and
the optional labels on the request. It omits account names and paths. The
[OpenTelemetry exporter](opentelemetry.md) sends the same fields as its resource.

The optional [Audit package](job-provenance.md) sends separate records that include
the machine name. Join these records to lifecycle callbacks using `RunContext.ProvenanceId`.
The dispatcher reserves this ID before discovery, so an ID alone does not guarantee collection.

## What is available

Every dispatcher identifies its own workflow instance. `SuperVersion` and `WorkflowVersion`
come from the loaded Super.Extensions and workflow assemblies. `DotNetVersion` is the
runtime framework description. `MachineName` and `UserName` describe the local process
environment. An unattended process can run under a service account.

Super Initialize takes a snapshot from the current executor. The pinned UiPath.Activities.Api
24.10.1 SDK annotates optional members with feature requirements. The
[reader tests](../tests/Super.Extensions.Tests/JobInformationTests.cs) compare those declarations
with actual getter calls. Each optional group also requires the base key.

| Executor feature | RunContext fields |
| --- | --- |
| `RunningJobInformation` | `JobId`, `ProcessName`, `ProcessVersion`, `WorkflowFilePath` |
| `RunningJobInformationV2` | `InitiatedBy` |
| `RunningJobInformationV7` | `ProjectDirectory` |
| `RunningJobInformationV8` | `TargetFramework` |
| `RunningJobInformationV9` | `ProcessKey`, `ProjectId`, `ResumeSuspended`, `IsChildExecutor` |

Missing features or unavailable individual getters yield null. A null flag means unknown.
For robots that need extra labels, set **Robot name**, **Folder name**, **Tenant name**
or **Organization ID** explicitly on the first Super Initialize. Blank inputs give nulls.
These are workflow-supplied values. Do not use them to grant access. The dispatcher
excludes Super Initialize's arguments from automatic capture, but extensions can always
see these labels through `RunContext`. The [redaction policy](redaction-policy.md)
filters workflow labels and Robot text fields. Values can be masked, tokenized or absent.
Use non-sensitive values. Keep authorization and file access independent of telemetry fields.

Check populated fields on the [target Robot](robot-compatibility.md#live-robot-matrix).
UiPath's [Get Current Job Info](https://docs.uipath.com/activities/other/latest/workflow/get-current-job-info)
is a useful comparison. The SDK declares folder, Robot and tenant fields on V3 and
organization ID on V5. Super leaves these getters unread. Their population on live
executors has yet to be verified.

## Trace identity and lifetime

If Super Initialize finds the [trace context of a caller](trace-context.md), the run has the caller's
trace ID. Otherwise a nonempty executor JobId GUID becomes 32 lowercase hexadecimal digits in displayed order.
For example, `813bc423-dc95-4196-9094-f0dca4d57a4e` gives
`813bc423dc9541969094f0dca4d57a4e`. Multiple workflows reporting the same job GUID therefore
share a trace ID and retain distinct workflow instance IDs. Without a usable GUID, or with
**Trace ID from job key** off, Super
uses [ActivityTraceId.CreateRandom](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.activitytraceid.createrandom)
per dispatcher. All forms use the [W3C trace ID format](https://www.w3.org/TR/trace-context/#trace-id).
The [OpenTelemetry exporter](opentelemetry.md) sends its spans with this ID, and
[Application Insights](app-insights-transactions.md) uses it as `operation_Id`. Use
[Inject Trace Context](trace-context.md#pass-the-context-on) to pass it to other systems. The SDK calls JobId a job identifier.
Verify that it equals your Orchestrator job key before using it for an external join.

The first successful Super Initialize binds the job. Repeating the activity keeps the same
snapshot and labels. A dispatcher registered by the host can report records earlier.
Those records have workflow identity only. Initialization can replace this preliminary
snapshot with one containing job details. Earlier callbacks keep their original snapshot.
When no job GUID or caller becomes available the preliminary trace ID is preserved. It is also
preserved after a span or a request to another system has used it.

If a host later binds Robot settings or a successful retry replaces a failed
configuration, Super applies the new redaction policy to the original metadata.
Subsequent callbacks receive a fresh snapshot with the same correlation IDs.
Existing identity fields remain unchanged. A pending fault crossing this boundary
loses its message because Super retains no original exception to filter again.

The default provider replays early records with the bound snapshot. [Reloading a workflow](workflow-attachment.md#persistence)
keeps the workflow ID and the trace ID. Super takes a new job snapshot.
The first execution's input labels are absent after a reload. They are never persisted by Super.

`Segment` is 1 and rises by one with each reload. `SegmentId` names the current part as a W3C span ID, and
`PreviousSegmentId` names the part before it. Both can be stored in your own records to join the parts of a
suspended job. See [how the ID is built](workflow-attachment.md#segments).

## Migrating from SuperRuntime

The legacy facade is obsolete. There is no process-wide last Robot or settings reader.

| Need | Use |
| --- | --- |
| Identify a workflow in a callback | `context.Run` |
| Identify it inside an activity | `SuperExtensions.ContextForRun(context)` |
| Log directly from an activity, even before initialization | `SuperExtensions.Log(context, message, level)` |
| Read settings in an extension constructor or callback | `SuperExtensions.CurrentSettings` during that synchronous call only |
| Share a workflow service with an activity | `SuperExtensions.GetActivationExtension<T>()` during synchronous discovery at initialization or reload. The activity supplies it through a default WF extension provider. |
| Log asynchronously | Save the delegate from `SuperExtensions.CaptureLogger()` during construction or a callback. It references only that job's executor, weakly. |
| Read [diagnostics](diagnostics.md) for the current workflow | `SuperExtensions.StatusForRun(context)` inside an activity or `SuperExtensions.CurrentStatus` in a synchronous extension callback |
| Check recent initialization status | `SuperExtensions.GetAttachStatus(workflowInstanceId)` |

The activity logging helper checks for the executor's LogMessage feature and tolerates
missing or failing loggers. Track Event uses it to warn the correct job if App Insights
is inactive or an explicit property fails to serialize. Inside other activities use
`ValueRedaction.ForRun(context).SerializeForRun(context, value)` to route serialization
warnings to the activity's executor. Tests cover [the warnings](../tests/Super.AppInsights.Activities.Tests/TrackEventTests.cs)
and [concurrent jobs, repeated initialization and callback failures](../tests/Super.Extensions.Tests/RunContextTests.cs).

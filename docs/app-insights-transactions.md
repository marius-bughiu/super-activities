# See a job as one Application Insights transaction

**M.Super.AppInsights.Activities** sends each job as one [request](https://learn.microsoft.com/en-us/azure/azure-monitor/app/data-model-complete).
Every activity below it is a dependency, and a fault is an exception at the activity that threw it.
The portal can then show the job as a tree with times, and list failed jobs under **Failures**.

Version 1 sent one custom event per activity. If your queries, alerts or workbooks read those events,
follow [the migration](#move-from-the-events-of-version-1) before you upgrade.

## Look at a first job

1. Install the package and [set the connection string](app-insights-connection.md).
2. Put **Super Initialize** first in the entry workflow. Under **Additional events** select
   **Activity hierarchy** and **Activity faults**. In XAML this is `AdditionalEvents="Hierarchy, Faults"`.
3. Run the process. The [startup line](diagnostics.md#reading-the-log) in the Robot log lists `AppInsights` in `sinks`.
4. In the Application Insights resource open **Logs** and run this query. Ingestion can take a few minutes.

   ```kusto
   requests
   | project timestamp, job = name, success, outcome = resultCode, duration, operation_Id
   | order by timestamp desc
   ```

5. To see the tree, open **Failures** or **Performance**, choose an operation with the name of your
   process and open a sample. The portal calls this view
   [end-to-end transaction details](https://learn.microsoft.com/en-us/azure/azure-monitor/app/failures-performance-transactions).

The [sample](../samples/opentelemetry/README.md) has a small workflow and the tree to expect.

Without **Activity hierarchy** Super works out the parents from the order of the records. Parallel branches
can then have the wrong parent. Without **Activity faults** there are no exceptions, and a failed job has
no exception type. Super logs one `SUPER-D010` warning in both cases. A workflow that contains
[Link Trace From Item](trace-context.md#connect-queue-items) or an activity for
[custom spans](custom-spans.md#faults-and-nesting-without-a-selection) sends both without a selection.

## What the job looks like

| In the workflow | Table | Fields |
| --- | --- | --- |
| The run in which Super Initialize runs | `requests` | `name` is the process, or the root activity if there is no process name. `resultCode` is the outcome, such as `Closed` or `Faulted`, or [`Unfinished`](#jobs-that-pause). `success` is false after a fault that nobody caught, an abort or a termination. |
| An activity | `dependencies` | `name` is the display name, `type` is `InProc` and `resultCode` is the state. `success` is false if the activity faulted. |
| A fault | `exceptions` | `type` is the exception class. The exception belongs to the dependency of the activity that threw it. |
| [Start Span](custom-spans.md#application-insights) | `dependencies` | An activity with the name and the attributes that you choose |
| **Add Span Event** and **Record Exception** | `customEvents` and `exceptions` | They belong to the dependency of the Start Span around them |
| **Track Event**, records of other Super packages | `customEvents` | As before, now with the fields below |

- A fault that a **Try Catch** handles gives an exception with `fault.handled` set to `true` and a
  successful request. The activity that threw it is a failed dependency.
- One fault gives one exception, although every container around it can fail too. Each
  [Record Exception](custom-spans.md#record-exception) adds one more.
- A canceled job or activity is not a failure. Its `resultCode` is `Canceled`.
- The container of a [queue item](trace-context.md) is a dependency with a link to the job that added the
  item. It is not a request, so the number of requests stays the number of runs.
- With **M.Super.Diagnostics.Activities** in the project, the request also has the counts of the
  [run summary](run-summary.md), and one more custom event has the whole summary.
- `timestamp` is the start of the job or activity. For the job this is the first workflow
  record that Super received, so the time that the Robot needed to start is missing.
- An [isolated workflow or a separate job](trace-context.md#start-an-isolated-or-separate-workflow) sends its own
  request. If it gets the trace context of its caller, its request is below the request of the calling job, beside
  the dependency of the activity that called it. **Get Trace Context** hands on the job, not a single activity.

[Activity rules](activity-rules.md), [capture levels](capture-level.md) and the [volume policy](volume-control.md)
choose the activities, as they did for the events. The children of an activity that is left out move up to
the next one that is sent. The request always leaves.

### Jobs that pause

A job that is unloaded while it waits, and resumes later, sends one request for each part. All parts have the same
`operation_Id`.

| Part | `resultCode` | `run.segment` | `run.suspended` | `run.outcome` |
| --- | --- | --- | --- | --- |
| Before a pause | `Unfinished` | 1, 2 and so on | `true` | Absent |
| Last | The outcome, such as `Closed` | The highest number | Absent | The outcome |

From the second part on, the request has a link to the one before it. The dimension `_MS.links` holds its
`operation_Id` and `id`. Activities that were still running at the pause have the `resultCode` `Executing` and the duration
until then. The time of the pause is in no request.

**`success` is `true` for an unfinished request.** Application Insights accepts only true or false, and a pause is
not a failure. The portal and its alerts therefore count this request as successful. A job that pauses and then
fails gives one successful and one failed request. Leave unfinished requests out of your own rates and alerts:

```kusto
requests
| where resultCode != "Unfinished"
| summarize jobs = count(), failed = countif(success == false) by name, bin(timestamp, 1d)
```

One job can still give several rows, one for each isolated workflow that it calls. The telemetry reference says how to
[count jobs](telemetry/1.2.0.md#count-jobs).

A run that Super could not follow to its end also has the code `Unfinished`, but no `run.suspended`. Local tests cover
the pause, the code and the link. A suspended job on a Robot is **unverified**.

### Fields on every item

| Column | Value |
| --- | --- |
| `operation_Id` | The [trace ID](run-context.md#trace-identity-and-lifetime) of the run. It is the caller's, or the job key without hyphens. |
| `operation_ParentId` | The scheduling activity, the job for its first activity, and the job for a custom event |
| `operation_Name` | The process, except for exceptions |
| `cloud_RoleName` | The process, otherwise `unknown_service:` and the program |
| `cloud_RoleInstance` | The computer, or `unknown` if the redaction policy drops its name |
| `application_Version` | The version of the process package |

The [exporter](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Monitor.OpenTelemetry.Exporter_1.10.0/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Customizations/Models/TelemetryItem.cs)
does not copy `operation_Name` to an exception. **A filter by it hides every fault**, so filter exceptions by
`cloud_RoleName` or `operation_Id`. A host that supplies no process name gets a request with the name of the root
activity, and its other items have no `operation_Name`.

The variables `APPLICATIONINSIGHTS_CLOUD_ROLE_NAME`, `APPLICATIONINSIGHTS_CLOUD_ROLE_INSTANCE` and
`APPLICATIONINSIGHTS_COMPONENT_VERSION` replace the last three for the whole executor. The
[exporter](https://github.com/Azure/azure-sdk-for-net/tree/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src)
reads them itself. **The names of the process and the computer now leave with every item.** To withhold one,
add a pattern for it to the [redaction policy](redaction-policy.md).

A Track Event without Super Initialize has the process, computer and version, but no operation. An application
that calls `TrackCustomEvent` outside a run sends no operation either. The redaction rules of that call also
apply to the names of the process and the computer.

### Dimensions

`customDimensions` of requests, dependencies and exceptions use the names of the
[telemetry conventions](telemetry/1.2.0.md) with the prefix `io.github.marius_bughiu.super.`. The setting
**Use versioned dimensions** affects custom events only.

| Item | Dimensions |
| --- | --- |
| All three | `schema.version`, `job.key` |
| Request | `run.outcome`, `run.segment`, `run.suspended`, `workflow.file`, `workflow.instance.id`, `process.key`, and `folder.name`, `robot.name`, `tenant.name` and `organization.id` if you enter them on Super Initialize |
| Dependency | `activity.type`, `activity.clr_type`, `activity.id`, `activity.instance.id`, `activity.state`, `activity.milestone`, and [your own attributes](custom-spans.md) |
| Exception | The dimensions of its dependency, `activity.display_name`, `workflow.file`, `fault.kind` and `fault.handled` |

A failed request or dependency also has `error.type`, without the prefix. `fault.kind` is `Business` for a
business rule exception and `System` for any other.

The exporter sends one `_OTELRESOURCE_` row to `customMetrics` with each batch that has spans. It holds the
role and the version again. To stop it, set the machine variable
`OTEL_DOTNET_AZURE_MONITOR_ENABLE_RESOURCE_METRICS` to `false`.

## Private data

| Data | Sent |
| --- | --- |
| Display names | After the [redaction rules](telemetry-capture.md). An activity rule with the level `Off` hides the activity and its name. |
| Argument values | Only with **Capture arguments**, as `activity.argument.` plus the name |
| Exception type | With **Activity faults**, or without it in a workflow with [custom spans or Link Trace From Item](#look-at-a-first-job) |
| Exception message | Only with **Capture exception messages**, after the redaction rules. Otherwise the text is `The message was not captured.`, because the exporter drops an exception without one. |
| Stack trace | Never. A stack can contain paths and values, and no setting of this package permits it. |

Without a stack the portal has no method to show. Use `activity.display_name` and `workflow.file` to tell
exceptions of one type apart.

## Useful queries

Slowest finished activities, without the containers that only add up their children:

```kusto
dependencies
| where type == "InProc" and resultCode == "Closed"
| extend activity = tostring(customDimensions["io.github.marius_bughiu.super.activity.type"])
| where activity !in ("Sequence", "Flowchart", "TryCatch", "Parallel")
| summarize samples = count(), p95Ms = percentile(duration, 95) by operation_Name, name
| order by p95Ms desc
```

Faults that nobody handled, with their place:

```kusto
exceptions
| extend handled = tostring(customDimensions["io.github.marius_bughiu.super.fault.handled"]),
         activity = tostring(customDimensions["io.github.marius_bughiu.super.activity.display_name"]),
         file = tostring(customDimensions["io.github.marius_bughiu.super.workflow.file"])
| where handled == "false"
| project timestamp, process = cloud_RoleName, type, activity, file, operation_Id
```

Everything about one job:

```kusto
union requests, dependencies, exceptions, customEvents
| where operation_Id == "813bc423dc9541969094f0dca4d57a4e"
| project timestamp, itemType, name, operation_ParentId, id, success, resultCode
| order by timestamp asc
```

`operation_Id` is the job key without hyphens unless a caller supplied the trace. To search by the job key,
use the dimension `job.key`. In a Log Analytics workspace the tables are `AppRequests`, `AppDependencies`,
`AppExceptions` and `AppEvents`, with [other column names](https://learn.microsoft.com/en-us/azure/azure-monitor/app/data-model-complete).

## Callers

If a system that starts the job supplies its [trace context](trace-context.md), the request continues that
trace and names the caller's operation as its parent. If both send to the same Application Insights resource,
or to resources that you query together, the transaction shows them together.

A caller can also say that it does not record its trace. Then the job sends **no request, no dependencies and
no exceptions**. Super logs one information message. **Track Event still sends its event**, as do the
[records](job-provenance.md) of other Super packages and the legacy events. A workflow sends a business event
on purpose, and a report that counts orders must not depend on the caller's sampling. These events keep the
caller's operation ID.

Super does no other sampling of its own here. Use the volume policy to send less.

## Move from the events of version 1

In version 2 the events per activity are off. Turn them on while something still reads them.

1. List the queries, alerts, workbooks and exports that read `customEvents` with the name `Activity`, or the
   name you chose in **Event name**.
2. Keep the events for them. Choose one way:
   - Set `SUPER_APPINSIGHTS_LEGACY_EVENTS=true` in the environment of the Robots **before** you deploy an upgraded
     project. Version 1 ignores this variable.
   - Upgrade the project in Studio as in the next step. **Before you publish it**, set **Project Settings →
     App Insights → Legacy events** to true for each execution mode. The setting does not exist in version 1.
3. Upgrade the packages of the project.
4. On **every Super Initialize** select **Activity hierarchy** and **Activity faults** under **Additional events**.
   An upgraded workflow has neither, because version 1 had no such property. Without them the project gets
   **no rows in `exceptions`**, a failed job has no exception type, and every job logs one
   `SUPER-D010` warning that names `Faults, Hierarchy`.
5. Publish and run a job. It sends both forms. The [query of version 1](../README.md#queries-on-legacy-events)
   returns rows. The [volume policy](volume-control.md) is new in version 2 and selects them, so a short
   successful job has fewer rows than before.
6. Rewrite each query with the table below and compare the results.
7. Turn **Legacy events** off, and remove the variable if you set it.

**Legacy events** stays for the whole of version 2. Version 3 will remove it together with
**Event name**. Track Event does not change and does not need the setting.

| `customEvents` | New place |
| --- | --- |
| `customDimensions.ActivityName` | `dependencies.name` |
| `customDimensions.State` | `dependencies.resultCode` |
| `customDimensions.DurationMs` | `dependencies.duration`, in milliseconds |
| `timestamp`, the end of the activity | `dependencies.timestamp` is the start |
| `customDimensions.ActivityType` | Dimension `activity.clr_type` |
| `customDimensions.ActivityId`, `ActivityInstanceId`, `Milestone` | Dimensions `activity.id`, `activity.instance.id`, `activity.milestone` |
| `customDimensions.WorkflowInstanceId` | Dimension `workflow.instance.id` of the request. Use `operation_Id` to group a job. |
| `customDimensions["Arg.Name"]` | Dimension `activity.argument.Name` |

The two forms can differ at the edges. An activity that was scheduled and never ran has
[no dependency](telemetry/1.2.0.md#spans). An activity that was still running when the job was aborted has a
dependency with the state `Executing` and no event.

### Volume and cost

Azure Monitor [bills the ingested data by size](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/cost-logs).

| Setting | Items for a run with *n* selected activities |
| --- | --- |
| Version 1 | *n* events |
| Version 2 | *n* dependencies, one request, one exception per fault and one metric per batch |
| Version 2 with **Legacy events** | The sum of both |

Average size of an item in a local test with ten activities, before compression:

| Item | Bytes |
| --- | --- |
| Event of version 1.0.1, written by the SDK that it used | 476 |
| Dependency | 1,078 |
| Legacy event of version 2, which also has the operation, process, version and duration | 711 |
| Request | 883 |
| Exception | 1,292 |

**Per activity that is sent, version 2 is therefore about 2.3 times as large as version 1**, and about 3.8 times
with **Legacy events** on. What a job costs also depends on how many activities are sent:

- Version 1 sent an event for every activity.
- By default version 2 sends the root and up to ten of the slowest other activities of a successful job that
  takes less than 30 seconds. With the sizes above, such a job sends less than before if it has more than about
  30 activities. Legacy events follow the same selection.
- A job that fails or takes 30 seconds or longer sends all eligible activities within the limits of the
  [volume policy](volume-control.md). **Here the full factor applies.** If this is too much, raise
  `slowRunMs`, set it to 0, or exclude activity types.

Your names and arguments change these numbers. Measure your own workspace, because the billed size differs from
the size on the network:

```kusto
union withsource = Table AppRequests, AppDependencies, AppExceptions, AppEvents, AppMetrics
| where TimeGenerated > ago(1d) and tobool(_IsBillable)
| summarize Items = count(), MB = sum(_BilledSize) / 1e6 by Table
```

Sampling settings of the Azure SDK do not apply. [More controls](https://github.com/marius-bughiu/super-activities/issues/104) are planned.

## Limits

- **Custom senders.** An application that supplies its own
  [IAppInsightsEventSink](../src/Super.AppInsights.Activities/IAppInsightsEventSink.cs) receives custom events
  only, one per activity as before. It has no operation, dependencies or exceptions.
- **Diagnostics library.** The exporter reads `System.Diagnostics.Activity` objects. .NET has no public way to
  give one a known ID, so Super sets three private members and tests them once at load. If a future version of
  the library moves them, Super logs one `SUPER-D020` warning and sends the legacy events instead.
- **`OTEL_SDK_DISABLED`.** The package uses the OpenTelemetry SDK. If this standard variable is `true` in the
  environment of the Robot process, App Insights is off for the whole job. No request, no Track Event and
  no legacy event leaves. Super logs one `SUPER-D020` warning. If a step sets it during the job, nothing new leaves
  from then on, and Super logs that telemetry may be lost. To turn off only the
  [OpenTelemetry exporter](opentelemetry.md#settings), use `SUPER_OPENTELEMETRY_ENABLED=false`. A sender that an application
  supplies itself is not affected.
- **Queue.** The queue of a run with requests holds 12,288 items. The last 64 places are for the request.
- **Length.** The exporter cuts dimension values at 8,192 characters.
- **Application Map.** The map [draws a component per role name](https://learn.microsoft.com/en-us/azure/azure-monitor/app/app-map)
  and finds others through HTTP calls. How it draws a job without such calls is not verified.

## What is verified

[Transaction tests](../tests/Super.AppInsights.Activities.Tests/TransactionTests.cs) run jobs against a local
endpoint and decode what the exporter sent. They compare every parent with the runtime's own records, and cover
handled and unhandled faults, cancellation, a caller, an unsampled caller, redaction, opt-ins, disabled
extensions and a rejected batch. [Conversion tests](../tests/Super.AppInsights.Activities.Tests/SpanActivityTests.cs)
compare the IDs with those that another trace exporter receives. They also cover a job that is suspended and resumed or
aborted, and `OTEL_SDK_DISABLED`.

No test contacts Azure. Rows in the tables, the portal's tree and the billed size are **unverified**. The
[live checks](robot-compatibility.md#verify-application-insights-transactions) list what to record.

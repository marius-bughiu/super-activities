# Application Insights fields and queries

## Requests, dependencies and exceptions

| Table | One row per | Main fields |
| --- | --- | --- |
| `requests` | Job, or run with its own Super Initialize | `name` is the process, `resultCode` the outcome, `success` false after a fault nobody handled, an abort or a termination |
| `dependencies` | Selected activity, with `type` set to `InProc` | `name` is the display name, `resultCode` the state, `success` false if it faulted |
| `exceptions` | Fault, at the activity that threw it | `type` is the exception class |

`timestamp` is the start and `duration` is in milliseconds. `operation_Id` is the same on
every item of a job, and `operation_ParentId` is the `id` of the scheduling activity.
`cloud_RoleName` is the process, `cloud_RoleInstance` the computer and
`application_Version` the process version. Custom events have these columns too.

A job that pauses sends a request with the `resultCode` `Unfinished` and another one after
it resumes, with a link to the first. `run.segment` counts the parts. `success` is true for an
unfinished one because the table has no third value. Add `| where resultCode != "Unfinished"`
to success rates and alerts.

Dimensions start with `io.github.marius_bughiu.super.`, for example `job.key`,
`activity.type`, `activity.instance.id`, `fault.kind` and `fault.handled`. The
[transaction guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md)
lists them all.

A field that is too long for Azure Monitor ends with `...[truncated, 10000 chars]`. A dimension
with the suffix `.length` has the original number of characters. Values are limited to 8,192
characters, keys to 150 and event names to 512. Seven `gen_ai.*` names for prompts, answers and tool
calls allow 262,144. A longer key ends with a hash. See
[long names and values](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md#long-names-and-values).

Recent jobs:

```kusto
requests
| project timestamp, job = name, success, outcome = resultCode, duration, operation_Id
| top 50 by timestamp desc
```

Faults and whether the workflow handled them:

```kusto
exceptions
| extend handled = tostring(customDimensions["io.github.marius_bughiu.super.fault.handled"]),
         activity = tostring(customDimensions["io.github.marius_bughiu.super.activity.display_name"])
| project timestamp, process = cloud_RoleName, type, activity, handled, operation_Id
| top 50 by timestamp desc
```

## Workbook, query functions and alert rules

The package has an Azure template in `tools/azure-monitor`. After an administrator has deployed it to the
Log Analytics workspace, these functions work in **Logs** of the workspace. The value in brackets is
the name of the Application Insights resource and optional.

| Function | Rows |
| --- | --- |
| `SuperJobs()` | Jobs with `Process`, `State`, `Failed`, `RunTimeMs`, `EndTime` and `Job`, the job key |
| `SuperFailedJobs()` | Failed jobs with `ExceptionType`, `Activity` and `FaultKind` of the exception that ended the job. `WorkflowFile` is the file of the run, not an invoked file. |
| `SuperJobTimeline(job)` | Requests, activities, exceptions and events of one job, in the order of time. Give the job key first. |
| `SuperActivityDurations()` | `P50Ms` and `P95Ms` by `Process`, `ActivityType` and `Activity` |
| `SuperErrorRate()` | `ErrorRatePercent` by `Process`, `Computer` and `Robot` |
| `SuperRuns()`, `SuperActivities()`, `SuperFaults()`, `SuperQueueItems()` | Single requests, activities, exceptions and queue items |
| `SuperLegacyActivities()` | The automatic events per activity. Only this function needs **Legacy events**. |

```kusto
SuperFailedJobs()
| project EndTime, Process, Job, ExceptionType, Activity, WorkflowFile
| top 20 by EndTime desc
```

Nobody has deployed the template or run these functions in Azure yet. The
[workbook guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-workbook.md)
has the deployment, all functions, the alert rules and their cost.

## Custom events

The automatic event per activity is sent only while **Legacy events** is on. Track Event
does not need that setting.

In `customEvents`, `name` holds the configured automatic event name (default
`Activity`) or the explicit Track Event name. Automatic events use the UTC
completion record time for `timestamp`. Track Event uses the UTC time when it queues the event.

## Dimensions of custom events

Values in `customDimensions` are strings. **Use versioned dimensions** defaults
to off. When enabled, prepend `io.github.marius_bughiu.super.` to each suffix
in the second column. A dash means the field is absent from that format.

| Default key | Version 1.2.0 suffix | Availability and meaning |
| --- | --- | --- |
| `WorkflowInstanceId` | `workflow.instance.id` | Workflow GUID on automatic and Track Event records |
| `OperationId` | `trace.id` | Run trace ID when available. Default format includes it only on Track Event |
| — | `job.key` | Executor job GUID when available |
| — | `schema.version` | Always `1.2.0` in this version |
| `ActivityName` | `activity.display_name` | Activity display name |
| `ActivityId` | `activity.id` | Definition ID within the workflow |
| `ActivityInstanceId` | `activity.instance.id` | Execution ID within the workflow instance |
| `ActivityType` | `activity.clr_type` | Full CLR type name |
| — | `activity.type` | Short CLR type name without generic arguments or arity |
| `State` | `activity.state` | `Closed`, `Faulted` or `Canceled` |
| `DurationMs` | `activity.duration_ms` | Elapsed milliseconds including waits, only with a matching start and valid interval |
| `Milestone` | `activity.milestone` | Optional label from the matching activity rule, subject to filtering |
| `Arg.` + name | `activity.argument.` + name | Eligible captured arguments after filtering |
| Caller key | `property.` + key | Explicit Track Event properties after filtering |

Only automatic events have activity fields. A run can have a trace ID without
a job GUID. `OperationId` repeats the native `operation_Id` for existing queries.

In either format, caller keys beginning with `uipath.` or `io.github.marius_bughiu.super.`
gain the prefix `io.github.marius_bughiu.super.property.`. Versioned events use
this prefix for all caller keys. In the default format `microsoft.*`, `ai.*`,
`super.property.*`, `{OriginalFormat}`, `enduser.id`, `enduser.pseudo.id` and
`user_agent.original` gain the prefix `super.property.`.

## Recent legacy events with default dimensions

Change the event name in both queries if **Event name** differs from `Activity`.

```kusto
customEvents
| where name == "Activity"
| where isnotempty(customDimensions.ActivityInstanceId)
| project timestamp, workflow = tostring(customDimensions.WorkflowInstanceId),
          activity = tostring(customDimensions.ActivityName),
          state = tostring(customDimensions.State),
          elapsedMs = todouble(customDimensions.DurationMs)
| top 50 by timestamp desc
```

## Duration of legacy events with versioned dimensions

This query excludes events with no measured duration. The default **Volume policy**
favors slower activities, so the percentile can overstate typical durations.

```kusto
customEvents
| where name == "Activity"
| where tostring(customDimensions["io.github.marius_bughiu.super.schema.version"]) startswith "1."
| extend activityType = tostring(customDimensions["io.github.marius_bughiu.super.activity.type"]),
         elapsedMs = todouble(customDimensions["io.github.marius_bughiu.super.activity.duration_ms"])
| where isnotempty(activityType) and isnotnull(elapsedMs)
| summarize p95Ms = percentile(elapsedMs, 95), samples = count() by activityType
```

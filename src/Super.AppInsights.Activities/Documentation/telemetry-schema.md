# Application Insights custom events

In `customEvents`, `name` holds the configured automatic event name (default
`Activity`) or the explicit Track Event name. Automatic events use the UTC
completion record time for `timestamp`. Track Event uses the UTC time when it queues the event.

## Custom dimensions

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
a job GUID. The correlation dimensions do not set Azure's native `operation_Id`.

In either format, caller keys beginning with `uipath.` or `io.github.marius_bughiu.super.`
gain the prefix `io.github.marius_bughiu.super.property.`. Versioned events use
this prefix for all caller keys. In the default format `microsoft.*`, `ai.*`,
`super.property.*`, `{OriginalFormat}`, `enduser.id`, `enduser.pseudo.id` and
`user_agent.original` gain the prefix `super.property.`.

## Recent completions with default dimensions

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

## Duration by activity type with versioned dimensions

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

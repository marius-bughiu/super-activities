# Run summary

At the end of a run Super sends one record that says what the run did. It has the number of
activities by state, the slowest activities, exceptions by type, queue transactions by status and
the delivery counters of Super itself. The counts are exact even if [sampling](volume-control.md)
keeps the single activities out of your telemetry.

## Turn it on

1. Install [M.Super.Diagnostics.Activities](../src/Super.Diagnostics.Activities) directly in the project.
2. Place **Super Initialize** first in the entry workflow. Under **Additional events** select
   **Activity faults** if you want exceptions by type.
3. Run the job. Every destination that accepts records receives an event named
   `io.github.marius_bughiu.super.job.summary`.

The summary is on by default. These settings work like all [Super settings](configuration.md).

| Setting | Default | Meaning |
| --- | --- | --- |
| `Super.Diagnostics.RunSummary.Enabled` | `true` | `false` stops counting and sending. The environment variable is `SUPER_DIAGNOSTICS_RUN_SUMMARY_ENABLED`. |
| `Super.Diagnostics.RunSummary.MaxSlowest` | 10 | Length of the list of the slowest activities, 0 to 50. |
| `Super.Diagnostics.RunSummary.IncludeMessages` | `false` | Adds the filtered message of the first exception in each group. The record then carries it to every destination. |

An invalid value or a missing asset turns the summary off and logs `SUPER-D014`. The job and the other
extensions continue.

A self-hosted application passes `new RunSummaryExtension()` to `UseSuperExtensions`. Put the settings above in its
`projectSettings`. One instance can serve several runs, and each run uses its own settings.

The [sample](../samples/run-summary/README.md) is a small workflow that reads its own summary.

## Where it goes

- **Application Insights** receives a custom event. The document is in the dimension `Record`. The
  [request](app-insights-transactions.md) of the job has the [counts](telemetry/1.2.0.md#run-summary).
- **OpenTelemetry** receives [attributes](telemetry/1.2.0.md#run-summary) on the job span. The counts are
  integers. The attribute `run.summary` holds the whole document.
- **Your own sink** receives it through `IRunRecordSink`, like the other [run records](job-provenance.md).
- **The workflow** reads it with [Get Run Summary](../src/Super.Diagnostics.Activities/Documentation/activities/GetRunSummary.md)
  as JSON and as a DataTable. Before the end, `partial` is `true`.

This query lists the jobs of the last day that had failed activities.

```kusto
customEvents
| where timestamp > ago(1d)
| where name == "io.github.marius_bughiu.super.job.summary"
| extend summary = parse_json(tostring(customDimensions.Record))
| extend failed = tolong(summary.activities.faulted), durationMs = todouble(summary.durationMs)
| where failed > 0
| project timestamp, process = tostring(summary.processName), job = tostring(summary.jobId),
          segment = toint(summary.segment), failed, durationMs, slowest = summary.slowest[0]
```

The document follows this [JSON schema](telemetry/run-summary/1.0.0.schema.json). It stays within 8,192
characters, because Application Insights [accepts no longer property value](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/service-limits#application-insights).
If necessary the lists lose their last entries and `truncated` is `true`. The counts stay complete.
With more than 16 destinations, `health.sinks` keeps the ones that lost the most events, `health.otherSinks` adds up
the rest and `truncated` is `true`.

If the operator set a [signed policy](signed-policy.md), the record names its ID, version and hash under `policy`.

## Activities

| Field | Counts |
| --- | --- |
| `executed` | Activities that started. Every activity that Super tracks counts, also a `Sequence`, a loop body, an expression and the inner activities of another one. |
| `closed`, `faulted`, `canceled` | Started activities by their final state. An activity with a handled fault counts as faulted. So does each container that the exception left. |
| `notStarted` | Activities that were scheduled and ended without running, such as a branch after a failure. |
| `retried` | Attempts after the first one in UiPath **Retry Scope** and in [Retry With Backoff](../src/Super.Activities). A loop of your own is not a retry. |
| `hidden` | Started activities with the capture level `Off` or `Summary`. |

A run that ends early can have more starts than ends. A resumed run can have more ends than starts.
`gaps` is `true` if Super lost records, for example because Super Initialize ran late and the buffer was full, or if
the summary was off for a part of the run.

### The slowest activities

`slowest` is ordered by duration, longest first. The duration is the difference between the times of the
start and the end record, so it includes waits. Read the list with these rules in mind.

- **Containers are not listed.** An activity that runs other activities, such as **Sequence**, **For Each**,
  **Parallel** or **State Machine**, takes the time of its content. So does the workflow itself. Expressions and the hidden parts of an activity are not
  listed either. In a [coded workflow](coded-workflows.md) every step is listed, also one that runs other
  steps. The run and its scopes are not.
- **Each run of an activity is one entry.** The slowest three passes of a loop can fill three places.
- **Parallel activities count in full.** Two branches that wait ten seconds at the same time are two entries
  of ten seconds. The sum of the list can be longer than the job.
- **An activity that began before a suspension** has no duration and is not listed.

### What Off means

The [volume policy](volume-control.md) and the capture levels decide which activities a destination
receives. They do not change the counts. With the [level](capture-level.md) `Off` or `Summary` an activity still counts, in
`hidden` too. Its name, type, duration and exception stay out of the record. With `Errors` only a failed activity
can be in the slowest list. If the whole run is `Off`, the record still leaves with counts only. An
unreadable volume policy or unreadable activity rules have the same effect. To send nothing, set
`Super.Diagnostics.RunSummary.Enabled` to `false`.

## Exceptions

Super counts an exception once, where it started, and notes whether a handler in the workflow recovered from
it. Up to ten groups name the exception type and the activity. Later groups count in `other`. If a rule
hides the source, the exception counts in `withheld`. A fault is `undecided` while it still travels to a
handler.

These numbers need **Activity faults** on Super Initialize, or an activity for
[custom spans](custom-spans.md#faults-and-nesting-without-a-selection) or
[Link Trace From Item](trace-context.md#connect-queue-items) in the workflow. Otherwise `observed` is `false` and the counts
are zero. `activities.faulted` is correct in both cases.

## Transactions

Super counts each **Set Transaction Status** activity that ends without an error. It reads the status from the
definition of the activity and never from an argument value.

| Case | Result |
| --- | --- |
| The status is a constant, as in the REFramework. In code, only the type name can stand before it, alone or with its whole namespace. | `successful`, `failedBusiness` or `failedApplication` |
| The status is a variable or another expression, possible [from System activities 25.10 on](https://docs.uipath.com/activities/other/latest/workflow/release-notes-uipath-system-activities) | `unknown` |
| [Continue On Error](https://docs.uipath.com/activities/other/latest/workflow/set-transaction-status) is on and the call fails | Counts, although the status was not set |
| The activity is in a workflow that runs as its own instance | Counts only in the summary of that instance, if it runs Super Initialize |
| A coded workflow calls `system.SetTransactionStatus` | Not visible to Super |

The [OpenTelemetry metrics](metrics.md) count transactions by the same rules, with the name of the queue.
The record has no transaction reference, item content or reason. Orchestrator remains the source for the
state of a queue.

## AI usage

With [M.Super.Governance.Activities](ai-usage.md) in the project the document has an `ai` object: AI calls, their
time, tokens, estimated units, reported cost and the budgets. They are estimates and not billing data. The budgets have the total of the job.
Without the package the object is absent.

## Health

`health` repeats the counters of [Get Super Status](diagnostics.md). At the end of a run Super first sends
everything else and waits for it, for up to half of the drain timeout of each destination. This includes what an
extension sends in `OnRunCompleted`, such as the last [security event](security-events.md). Then Super reads
the counters and sends the summary last, in the time that is left. The `dropped` and `failed` counts therefore equal what Get Super Status and the
[log summary](diagnostics.md#reading-the-log) report at the end of the run. Three exceptions remain.

- The summary cannot count its own delivery. `accepted` is one higher afterwards. If this last event fails,
  so is `failed`. The log summary shows it.
- If a destination does not answer in time, its events are `pending`. They can still fail later.
- The summary misses events that an extension of your own sends in its `Dispose` method. Send them in
  `OnRunCompleted` instead.

A destination costs one drain timeout in total, whether it is down or only slow. The summary adds no second one.

## Suspended jobs

A job that waits for a [persistence activity](workflow-attachment.md) can leave the Robot and continue later. Each part has
its own summary with its own counts. `segment` numbers the parts from one, like
[`run.segment`](telemetry/1.2.0.md#suspended-jobs) on the job span. `suspended` is `true` if the
workflow was saved to continue later. Such a part has no `outcome`. Join the parts by
`workflowInstanceId` and add their counts.

```kusto
customEvents
| where name == "io.github.marius_bughiu.super.job.summary"
| extend summary = parse_json(tostring(customDimensions.Record))
| summarize parts = count(), executed = sum(tolong(summary.activities.executed)),
            ended = countif(tostring(summary.suspended) == "false") by run = tostring(summary.workflowInstanceId)
```

If the process ends without warning, no summary leaves.

## Privacy and cost

Names follow the [redaction policy](redaction-policy.md) and credentials that the run knows are removed. Argument
values are never read. Display names, the process name and the names of exceptions can still describe your
business. Set `MaxSlowest` to `0` or hide activities with [rules](activity-rules.md) if names must stay on the Robot.

Memory does not grow with the length of a run. Super keeps the counts, the slowest entries, ten exception groups
and one entry for each activity in the definition.

The checks on a licensed Robot are [still open](robot-compatibility.md#check-the-run-summary).

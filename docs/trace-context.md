# Connect the traces of several jobs

A process often starts elsewhere. A web request starts a job, a dispatcher fills a queue, and a
performer calls an API. Super passes the [W3C trace context](https://www.w3.org/TR/trace-context-2/)
between these parts, so a trace backend can show them together.

- **Super Initialize** continues the trace of the system that started the job.
- **Get Trace Context** and **Inject Trace Context** pass the job's own context on.
- **Link Trace From Item** connects the processing of a queue item to the job that added it.

These activities are part of `M.Super.Extensions`. They work after Super Initialize even in a project
without an exporter, so a process that sends no traces can still pass a context on. Install
[M.Super.OpenTelemetry.Activities](opentelemetry.md) or
[M.Super.AppInsights.Activities](app-insights-transactions.md) to send the spans.

The [sample](../samples/trace-context/README.md) has a dispatcher and a performer. A second
[sample](../samples/child-workflow/README.md) follows a job into an isolated workflow.

## Continue the caller's trace

Super Initialize looks for a `traceparent` value in this order and uses the first valid one:

| Order | Source | Use it for |
| --- | --- | --- |
| 1 | **Trace parent** and **Trace state** on Super Initialize | A workflow that already has the value, such as a request header |
| 2 | The arguments `in_TraceParent` and `in_TraceState` of the workflow that contains Super Initialize | A job that another process starts, with any Robot version |
| 3 | The variables `TRACEPARENT` and `TRACESTATE` of the job | A job that a tool or an API client starts, with Robot 25.10 or later. Also applies to coded workflows. |
| 4 | The job key, unless **Trace ID from job key** is off | Every other job |
| 5 | A random ID | A run without a job, such as a test host |

The trace state comes from the same place as the trace parent. It is ignored without one.

Super reads these values again for each run and never keeps them for the next one, because an executor
process can run several jobs.

### Set the variables

The names follow the [OpenTelemetry specification](https://github.com/open-telemetry/opentelemetry-specification/blob/main/specification/context/env-carriers.md)
and are uppercase. With Robot 25.10 or later, enter them in the
[Environment Configuration](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-jobs)
of the job.

```text
TRACEPARENT=00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01
```

- Set them for one job only. On a process, a trigger or a machine, one value would put all
  jobs into the same trace.
- UiPath's [public TypeScript SDK](https://github.com/UiPath/uipath-typescript/blob/main/src/models/orchestrator/processes.types.ts)
  has the field `environmentVariables` in its request to start a process. Whether the API passes
  it on to every kind of robot is [not verified](robot-compatibility.md#verify-trace-context).
- Older Robots do not support the field. Use job arguments.

### Use job arguments

1. Add the `String` arguments `in_TraceParent` and `in_TraceState`, both with the direction **In**, to the
   entry workflow of the started process. Upper and lower case do not matter.
2. Place Super Initialize in this workflow, as usual. It reads the arguments without a binding.
3. In the process that starts the job, run **Inject Trace Context** with **Keys** set to **Job arguments**
   on the dictionary of input arguments. An API client sets the same names in the input arguments.

Super reads arguments that are visible where Super Initialize runs. If it is in an invoked workflow, that
workflow needs the arguments.

### Use the job key

A job without a caller gets its job key without hyphens as its trace ID. You can then find the trace of
a job in Orchestrator without a lookup. Set **Project Settings → Super Extensions → Trace ID from job key**
to `False`, or `SUPER_EXTENSIONS_TRACE_ID_FROM_JOB_KEY=false`, to get a random ID.

The job key is identical in every workflow instance of a job. Several calls of Super Initialize in
[separate instances](opentelemetry.md#read-a-trace) therefore share one trace. With a random ID each instance
has its own.

### After a suspension

A job that is suspended keeps its trace. Super saves the trace ID and the caller's span with the workflow,
so the source of the ID does not matter, and a random ID stays too. Each part has its own job span with a
link to the part before it. See [suspended jobs](opentelemetry.md#suspended-jobs).

The new host can supply another context in `TRACEPARENT`. If it belongs to the same trace, it becomes the
parent of the later part. Otherwise the job span of that part gets a second link to it. Explicit inputs and
arguments are not read again. The trace state is not saved, so later parts have one only if `TRACEPARENT`
and `TRACESTATE` supply it.

### When the caller becomes known too late

A test host can report activities before Super Initialize runs. If one of their spans has already
left, the trace keeps its ID. The caller then appears as a [span link](https://opentelemetry.io/docs/concepts/signals/traces/#span-links)
on the job span. This does not occur on a Robot, where tracking starts with Super Initialize. The
activities on this page do nothing before Super Initialize in any host.

### When the caller does not record its trace

The last part of a `traceparent` says whether the caller records the trace. If it does not, Super sends
no spans for this job and logs one information message. It still passes the context on. A caller can
therefore turn off tracing for a job. In Application Insights this stops the request, the dependencies and
the exceptions. What a workflow sends on purpose is not part of the trace. **Track Event**, the records of
other packages and [legacy events](app-insights-transactions.md#callers) still leave, with the caller's trace ID.

## Pass the context on

**Get Trace Context** returns **Trace parent** and **Trace state** as text. Use it where you need single
values. **Inject Trace Context** adds them to a dictionary.

| Property | Meaning |
| --- | --- |
| Target | A dictionary with `String` keys and `String` or `Object` values. Create it before this step. |
| Keys | **Message** adds `traceparent` and `tracestate` for HTTP headers and queue items. **Job arguments** adds `in_TraceParent` and `in_TraceState`. |
| Overwrite | Off by default. A dictionary that already has one of the two names, in any case, stays unchanged. |
| Injected | True if the dictionary now has the context of this job. |

The new parent is the job span. It is in every trace that Super sends, whatever the
[volume policy](volume-control.md) selects. If this job sends no spans and has a caller, the caller's own
context goes on unchanged, so the next system does not refer to a span that is missing.

`tracestate` appears only if the caller sent one. Super copies it and never adds an entry. A
[queue item](#connect-queue-items) does not always get it.

### HTTP requests

Super does not add headers to requests on its own. Its [own requests](outbound-http.md) carry none either.

1. Create a `Dictionary(Of String, String)` for the headers and run **Inject Trace Context** on it.
2. Pass the dictionary to your HTTP activity as its headers. If the activity needs one value per header,
   use **Get Trace Context** and add the header `traceparent`. Skip `tracestate` if it is empty.

Send the headers only to systems that may know about your trace. They hold random IDs and whatever the
caller put into `tracestate`.

### Start another job

Run **Inject Trace Context** with **Keys** set to **Job arguments** on the dictionary of arguments. If the
activity shows the arguments of the process, bind the outputs of **Get Trace Context** to them instead.
The job continues the same trace below your job span.

### Start an isolated or separate workflow

A workflow that runs in another executor does not see the caller's Super Initialize. Give it the context in
an argument:

1. Add the `String` argument `in_TraceParent` to the called workflow. Add `in_TraceState` if your callers use
   a trace state.
2. Run **Get Trace Context** before the call and pass its outputs to these arguments.
3. If the called workflow is an entry point of its own process, as with **Start Job**, **Run Job** and
   **Run Parallel Process**, place **Super Initialize** first. It reads the arguments without a binding. The Workflow
   Analyzer reports [SUPER-001](governance.md) as an Error for an entry point without it.
4. In a workflow file that is no entry point, Super Initialize is optional. Without it the file needs an
   activity of a package that uses Super Extensions, such as **Super Scope**, **Get Trace Context** or
   **Track Event**. It then [attaches by itself](workflow-attachment.md#attach-without-super-initialize) if it
   receives a valid value. Activities such as **Retry With Backoff** and **Validate JSON Schema** do not count and
   log no message about it. See the [list of packages](workflow-attachment.md#attach-without-super-initialize).

The job span of the called workflow is then below your job span. The
[sample](../samples/child-workflow/README.md) shows both files.

| Pattern | What carries the context | What is known |
| --- | --- | --- |
| **Invoke Workflow File** | Arguments | UiPath describes a separate process only for **Isolated**. Whether the file gets its own workflow instance is not verified. Super Initialize in the caller can already record its activities, so test before you add another one. |
| **Invoke Workflow File** with **Isolated** | Arguments | UiPath documents [a separate Windows process and arguments as JSON](https://docs.uipath.com/activities/other/latest/workflow/invoke-workflow-file). Whether that process inherits variables of the caller's process is unknown. |
| **Start Job** or **Run Job** | Job arguments, or [the job's variables](#set-the-variables) | [Job arguments](https://docs.uipath.com/activities/other/latest/workflow/start-job) are documented. The new job runs in an executor that its Robot starts, so it has no variables of the caller's process. |
| **Run Parallel Process** | Arguments | UiPath documents [input arguments and a separate job for each run](https://docs.uipath.com/activities/other/latest/workflow/begin-process), for attended processes only. Whether the variables of the caller's process arrive is unknown. |
| Resume after a suspension | The saved workflow | UiPath documents that [another Robot can resume the job](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/working-with-long-running-workflows). Super needs neither arguments nor variables. |

Do not set `TRACEPARENT` with `Environment.SetEnvironmentVariable` in a workflow. The next job in the same
executor would read it. None of these patterns is verified on a Robot yet. The
[checks](robot-compatibility.md#coverage-across-executors) say what to look for.

### Call an MCP server

The [MCP activities](mcp.md#follow-each-call) put both values into the `_meta` field of each request, as the
[specification](https://modelcontextprotocol.io/specification/2026-07-28/basic) describes.

### Run a coding agent

[Run Coding Agent](coding-agents.md#follow-each-run) sets both variables in the environment of the agent. The variables of the
executor stay as they are.

### Call other systems from C# code

A [coded workflow](coded-workflows.md#connect-the-traces-of-several-systems) reads the same values from
`SuperCode.Run`.

## Connect queue items

In the dispatcher:

1. Create a `Dictionary(Of String, Object)` with the values of the item.
2. Run **Inject Trace Context** on it with **Keys** left at **Message**.
3. Pass the dictionary to **Add Queue Item** as its item collection. The item now has a `traceparent`
   entry in its specific content.

In the performer:

1. Put all steps for one item into one **Sequence**. In the REFramework, put a Sequence around the step
   that invokes `Process.xaml`. Which activities of an invoked workflow a Robot reports is
   [not verified](robot-compatibility.md#verify-opentelemetry-traces).
2. Make **Link Trace From Item** the first step of this Sequence. Set **Specific content** to
   `in_TransactionItem.SpecificContent`. **Queue name** and **Item ID** are optional.

The Sequence becomes a consumer span with the name `process` and the queue name. It has a link to the
job that added the item, and the item's steps are below it. It is always in the trace, even though the
[default policy](volume-control.md) leaves out nested sequences. It has the status Error if a fault left
the Sequence, also if a **Catch** further out handled the fault.

This works without a selection under **Additional events** on Super Initialize. If the workflow of Super
Initialize contains Link Trace From Item and a trace exporter is on, Super records **Activity hierarchy**
and **Activity faults** for the trace. The [fault details](opentelemetry.md#read-a-trace) are then in the
trace too. Other extensions still need their own selection.

The span has a link and not a new parent, because one performer job handles items from many dispatchers.
Every item stays in the trace of the job that processed it. This follows the
[OpenTelemetry messaging conventions](https://opentelemetry.io/docs/specs/semconv/messaging/messaging-spans/).
They are still in development, so the names of the `messaging.*` fields can change.

- An item without a `traceparent` entry changes nothing and causes no warning. Do not check for it with an
  **If** around this step. The If would then be the consumer span and end before the item is processed.
- If one container handles several items, its span has a link for each, up to 128.
- If an [activity rule](activity-rules.md) hides the container, the next visible activity around it gets the
  link. Without one it is on the job span. The same applies if Super does not know the workflow that
  contains the step.
- Super does not read items on its own. That would need the output of **Get Transaction Item**, which is
  business data that tracking must not collect.

Anybody who can view the queue sees the two entries. Add them only to queues where this is acceptable, and
never put names or business data into `tracestate`. If the queue has a schema that forbids other
properties, allow these two.

A `tracestate` from another vendor can contain `[` or a double quote. According to
[UiPath](https://docs.uipath.com/activities/other/latest/workflow/add-queue-item), text arguments of Add Queue Item
cannot contain them. With **Keys** set to **Message**, Inject Trace Context therefore leaves such a
`tracestate` out of a dictionary with `Object` values. The link does not need it. Headers with `String`
values and job arguments keep it. If you add the value from **Get Trace Context** to an item yourself,
check it first.

## What Super accepts

Super follows the level 2 draft of the W3C recommendation and sends version `00`.

- The IDs must be lowercase hexadecimal and not all zero. Version `ff` is invalid. A later version is
  accepted, and only its IDs and the sampled flag are used.
- Super copies the sampled and random flags of version `00` and clears all others.
- `tracestate` can have up to 32 entries and 512 characters. Longer text loses entries of more than
  128 characters first and then entries at its end. Super ignores a second entry with the same key.
- A malformed `traceparent` is ignored, and the next source applies. A malformed `tracestate` is dropped and
  the valid `traceparent` stays. In both cases Super logs one warning with the code `SUPER-D022`. The warning
  names the source and never repeats the value.

Treat an incoming context as untrusted text. Somebody who may start jobs or add queue items can choose the
trace that a job joins, or stop its spans with the sampled flag. Super's activities never fail because of it.
Super passes a valid `tracestate` on as it is, so other systems can see text that the caller chose.

## If the parts are not connected

| Observation | What to do |
| --- | --- |
| `SUPER-D022` with `malformed trace context` | Check the value at the source that the message names. A job key is not a `traceparent`. |
| `SUPER-D022` with `no effect without a successful Super Initialize` | Place Super Initialize before the step in the same workflow instance. An isolated workflow needs its own, or a context in `in_TraceParent`. |
| **Injected** is false without a warning | The dictionary already has a context, or `SUPER_DISABLED` is on. Turn on **Overwrite** to replace it. |
| **Linked** is false | The item has no `traceparent`, or this job sends no spans. |
| No spans, and the log says that the caller does not record this trace | The value ends in `-00`. Turn on sampling in the calling system. |
| All jobs are in one trace | Remove `TRACEPARENT` from the machine or the process. |
| The caller's span is missing in the backend | The calling system must send its spans to the same backend. |

The Workflow Analyzer rule [SUPER-008](governance.md) reports a queue or job step without a visible context.

## UiPath's own traces

Super reads none of the platform's trace variables. No UiPath document that we found on 2026-12-23 says that
Robot sets `TRACEPARENT` for an RPA job. UiPath documents that Maestro
[sends a `traceparent` header](https://docs.uipath.com/maestro/automation-cloud/latest/user-guide/external-agent-traces)
to external agents. To join a trace that started there, pass the value to the job as an argument.
Joining Super's traces with those of the platform is a
[separate item](https://github.com/marius-bughiu/super-activities/issues/141).

## What is verified

The [context tests](../tests/Super.Extensions.Tests/TraceContextTests.cs) check the format. The
[workflow tests](../tests/Super.OpenTelemetry.Activities.Tests/TraceContextTests.cs) run both sample
workflows, check the headers that a local HTTP server receives and decode the exported links. They use a
workflow host and not a Robot. A [process test](../tests/Super.Extensions.Tests/SeparateProcessTests.cs) runs
a child workflow in a second .NET process. Runs with real queues, job variables and Studio are
[not verified yet](robot-compatibility.md#verify-trace-context).

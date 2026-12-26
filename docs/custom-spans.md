# Add your own spans to a trace

Super records a span for each activity. Four more activities in **M.Super.OpenTelemetry.Activities** add
what only your workflow knows, such as the invoice that it works on.

| Activity | Purpose |
| --- | --- |
| **Start Span** | A container. Its steps run in order within one named span. |
| **Add Span Attributes** | Adds values to the current span or to the span of the job |
| **Add Span Event** | Marks a moment in the current span |
| **Record Exception** | Notes a caught exception on the current span and can give it the status Error |

They work with every destination for traces. These are the [OpenTelemetry exporter](opentelemetry.md) and
[Application Insights](app-insights-transactions.md). Super uses names, values and spans of the same tree for
both, so a Start Span takes its place between the activities around it.

## Add a first span

1. Set up [OpenTelemetry](opentelemetry.md#send-a-first-trace) or
   [Application Insights](app-insights-transactions.md#look-at-a-first-job). Install
   `M.Super.OpenTelemetry.Activities` for the activities in both cases.
2. Put **Start Span** around the steps that belong together. Enter a **Name**, such as `Process invoice`.
3. Add rows under **Attributes**, such as `invoice.id` with the variable that holds the number.
4. Run the process and open its trace. The steps are below `Process invoice`.

The [sample](../samples/custom-spans/README.md) uses all four activities and shows the trace to expect.

If you use only Application Insights, set **Project Settings → OpenTelemetry → Enabled** to **False** or
the variable `SUPER_OPENTELEMETRY_ENABLED=false`. Otherwise the exporter warns once per job that it has no address.

## Which span is the current one

The current span is the innermost **Start Span** around the step. Without one it is the span of the job. The
container of a [queue item](trace-context.md#connect-queue-items) counts like a Start Span.

An ordinary activity such as a Sequence is never the current span. The [volume policy](volume-control.md)
can leave it out of the trace, and your values would be lost with it.

**Add Span Attributes** can also change the job. Set **Target** to **Root**. In a workflow that has
[its own instance](trace-context.md#start-an-isolated-or-separate-workflow) this is the job span of that instance.

The three steps have no spans of their own. If an input of a step fails, the step does have a span with the
status Error, so you can find the cause.

## Faults and nesting without a selection

One of the four activities anywhere in the workflow of Super Initialize is enough for Super to record **Activity
hierarchy** and **Activity faults** for the trace. You do not have to select them under **Additional events**. This
applies to the whole job and not only to your spans:

- All exceptions in the job appear in the trace with their type, also those that a **Try Catch** handles. In
  Application Insights each is a row in `exceptions`. If you had no selection before, expect more rows and check
  alerts that count them. An [activity rule](activity-rules.md) can still hide an activity and its exception.
- Activities have their exact parents, also in parallel branches.
- The [run summary](run-summary.md) counts exceptions by type.

Other extensions, such as the [flight recorder](flight-recorder.md), still need their own selection.

## Choose names and values

- **Span names.** Use few different names and put the data into attributes. Backends group by name. `Process
  invoice` is good, `Process invoice 4711` is not.
- **Attribute names.** Use lowercase words with dots, such as `invoice.supplier.id`. Names that start with
  `io.github.marius_bughiu.super.`, `uipath.`, `otel.` or `exception.`, and the name `error.type`, are reserved.
  Studio shows a validation error for them.
- **Values.** Text, Boolean values, whole numbers and numbers with decimals keep their type. A Decimal becomes a
  floating point number. If it does not fit without loss, it becomes text. Other values become text or
  JSON, as in **Track Event**. A row without a value is left out.
- **Same name twice.** The last value wins. An attribute that Super itself sets always wins over yours.
- **Kind.** Keep **Internal** unless the span describes a call to another system (**Client**), work that you
  hand over (**Producer**) or work that you received (**Consumer**, **Server**). See the
  [definition](https://opentelemetry.io/docs/specs/otel/trace/api/#spankind).

One span takes up to 128 attributes and 128 events from the workflow, together about 200,000 characters. The job
span has the same limits. Super leaves out what exceeds them and warns once with `SUPER-D026`.

## Failures

If a step in a Start Span fails and nothing inside handles it, the span has the status Error and `error.type`. The
exception continues unchanged, with its stack trace. If a **Try Catch** inside handles the fault, the span has no
status, which means that it did not fail.

### Record Exception

Super already adds an exception to the activity where it started, without **Record Exception** and
[without a selection](#faults-and-nesting-without-a-selection). Use **Record Exception** in a **Catch** to note it on
your own span too. Your trace then has two entries for one exception.

| Data | Sent |
| --- | --- |
| Type of the exception, and whether it is a business or a system fault | Always |
| Message | Only if **Capture exception messages** is on for the destination, after the [redaction rules](redaction-policy.md) |
| Stack trace | **Never.** A stack can contain paths and values. No setting of Super permits it. |

The activity does not change or throw the exception. A **Rethrow** after it keeps the original stack trace.

**Set error status** marks the current span as failed. Without a Start Span this is the job, which then looks
failed in the trace although it succeeded. OpenTelemetry's variable `OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN=logs`
[removes the exception](opentelemetry.md#settings) from the spans of the OTLP exporter. The status stays.

## What always holds

- **No effect on the workflow.** Without a destination the steps in Start Span run as usual and the other
  three activities do nothing. Super writes one warning per run with `SUPER-D026`. It writes none if you
  [turned Super off](configuration.md) or if the caller of the job does not record its trace.
- **Private data.** Every name and value passes the redaction policy. With `allowListOnly`, list the attribute
  names under `properties`. An activity that is marked **Private**, or is inside one, adds only the kind and
  the type of an exception. The messages of its exceptions and of their inner exceptions also stay out if you record
  them outside. No filter recognizes every sensitive value, so keep sensitive data out.
- **Credentials that the job reads later.** When the workflow or Super reads another credential, such as an OAuth token,
  Super searches the spans that it still holds for it. A text that repeats the credential becomes `[redacted]`. So does a text
  that was shortened or masked, or that came from an object, because it could have only a part of the credential. An attribute
  whose name repeats the credential is left out. Other texts, numbers and dates stay. What was already sent cannot be changed
  anymore.
- **Selection.** You asked for a Start Span, so it is sent even if the volume policy leaves out other
  successful activities. It counts towards `perJob` and `perMinute`. Beyond these limits it is sent only if a step
  or a [log message](logs.md#which-span-a-message-names) inside it was already sent.
- **Rules.** An [activity rule](activity-rules.md) or a [capture level](capture-level.md) can hide a Start Span. `Off` and
  `Summary` always hide it, `Errors` unless it fails. A fault that a **Try Catch** around the scope handles counts as a failure too.
  What its steps add goes to the next span that no rule can hide, because the outcome is still open at that time. The
  levels also apply to the three steps themselves. `Errors` keeps only Record Exception.
- **Suspended jobs.** A Start Span that is open when the job pauses ends there. The [next part](workflow-attachment.md#segments)
  continues with a new span of the same name and kind. A name that a rule shortened or masked becomes `[redacted]`
  there, because the next part can know other credentials. Attributes and events stay on the part in which you
  added them.

## Application Insights

| In the workflow | Table |
| --- | --- |
| Start Span | `dependencies`, with the type `InProc`. **Kind** has no effect. |
| Attributes | `customDimensions` of the dependency, or of the request for the job. All values are text. |
| Add Span Event | `customEvents`, below the dependency |
| Record Exception | `exceptions`, below the dependency. `fault.handled` is absent. |

On requests, dependencies and exceptions, names that start with `az.`, `client.`, `db.`, `gen_ai.`, `http.`,
`messaging.`, `net.`, `network.`, `peer.`, `rpc.`, `server.` or `url.` get the prefix `super.property.`. The Azure
exporter would otherwise use them to replace the name and the type of the item and drop the value. The fields that
[Link Trace From Item](trace-context.md) adds stay without it. The [names that Track Event changes](app-insights-connection.md)
get the prefix on all items.

A name, key or value that is too long for Azure Monitor arrives [shortened, with a marker and its original
length](app-insights-transactions.md#long-names-and-values).

Compare the invoices that were slow:

```kusto
dependencies
| where name == "Process invoice"
| project timestamp, duration, success, invoice = tostring(customDimensions["invoice.id"]),
          amount = todouble(customDimensions["invoice.amount"]), operation_Id
| top 20 by duration
```

Find what happened inside a span:

```kusto
dependencies
| where name == "Look up supplier"
| project operation_Id, id, started = timestamp
| join kind=inner (union customEvents, exceptions) on operation_Id, $left.id == $right.operation_ParentId
| project timestamp, itemType, name, type, operation_Id
| order by timestamp asc
```

**Track Event** also writes to `customEvents`, but below the job and without OpenTelemetry. Choose it for business
events that you count. Choose **Add Span Event** for a moment that explains a span.

## Activities of UiPath with similar names

- [Process Tracking Scope](https://docs.uipath.com/activities/other/latest/workflow/process-tracking-scope),
  [Track Object](https://docs.uipath.com/activities/other/latest/workflow/track-object) and
  [Set Trace Status](https://docs.uipath.com/activities/other/latest/workflow/set-trace-status) send data for
  process mining to UiPath. Set Trace Status ends such a trace as successful or failed.
- The activities on this page send nothing to UiPath, and those send nothing to your trace. You can use both in
  one workflow.

## If something is missing

| What you see | What to do |
| --- | --- |
| The warning `SUPER-D026` says that there is no destination | Put **Super Initialize** first and check the [exporter](opentelemetry.md#if-no-trace-arrives) or the [connection](app-insights-connection.md). |
| An attribute is on the job and not on your span | The step is outside the Start Span, or a rule hides the span. |
| An attribute is missing | Its value is empty, the redaction policy removed it, or the step is private. Look for `SUPER-D026` too. |
| The exception has no message | Turn on **Capture exception messages** for the destination. |

## What is verified

The tests run the activities on .NET 8 and .NET 10 and read the spans as a
[collector](../tests/Super.OpenTelemetry.Activities.Tests/CustomSpanTests.cs) and as
[Application Insights](../tests/Super.AppInsights.Activities.Tests/CustomSpanTests.cs) receive them. The tests also
run the sample. Runs on a Robot, the designer in Studio and the portal are
[not verified yet](robot-compatibility.md#verify-custom-spans).

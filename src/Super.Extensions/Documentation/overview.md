**Super Initialize** connects workflow tracking to extensions in the project's
direct dependencies. An extension receives the activity records the runtime delivers
for this workflow instance. A start record can arrive after the activity body runs.

Use [Super Scope](activities/SuperScope.md) when a policy needs to check a step
before it runs. The scope checks only direct children. Without a registered
interceptor it runs them in order without policy checks.

## Project setup

1. Install the extension package as a direct dependency. For example,
   **M.Super.AppInsights.Activities** brings in **M.Super.Extensions**.
2. Place **Super Initialize** first in each XAML entry point, including test cases.
   One **Load Configuration** may precede it in the same Sequence.
   A workflow that runs in another executor and receives a trace context in
   `in_TraceParent` can [attach by itself](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
   if it contains an activity of this package or of an extension package.
3. Configure the process environment or supply the optional **Configuration**
   and **Credentials** dictionaries on [Super Initialize](activities/SuperInitialize.md).
   Keep secrets out of the workflow definition.
4. Check `status`, `sinks` and `extension inventory` on the Robot startup line.
   The inventory lists extension types and assembly versions. An empty inventory
   means no extension was selected.
   When `SUPER_DISABLED=true`, Super reports the disable switch and skips attachment.

## Coded workflows

C# workflows cannot contain **Super Initialize**. Add the
[adapter](https://github.com/marius-bughiu/super-activities/blob/main/docs/coded-workflows.md)
to the project once. Then use `SuperCode.Step`, `SuperCode.Scope` and `SuperCode.Track`
to report the parts that matter to the same extensions.

## Check a workflow

Place [Get Super Status](activities/GetSuperStatus.md) after initialization. Bind
**Status** to a `Super.Extensions.SuperStatus` variable to check the latest attach
result, loaded extensions and delivery counters. A new read gives a fresh snapshot.
After the run, check `Super run summary` for dropped, failed or pending events.
Set `SUPER_DIAGNOSTICS=1` in the job environment for additional Verbose detail.

Use [Check Super Connections](activities/CheckSuperConnections.md) to test
registered HTTP destinations. Configure **Outbound HTTP** in **Project Settings →
Super Extensions**. The default uses system proxy and trust settings. To connect
directly, enter `{"proxyMode":"none"}`. Keep passwords out of this JSON. For
proxy credentials use a named asset or the Credentials input.

## Connect the traces of several jobs

A job continues the trace in its `TRACEPARENT` variable or in its `in_TraceParent` argument.
Use [Inject Trace Context](activities/InjectTraceContext.md) on HTTP headers, job arguments or
the content of a queue item, and [Get Trace Context](activities/GetTraceContext.md) for single
values. In the job that processes a queue item, use
[Link Trace From Item](activities/LinkTraceFromItem.md). An exporter such as
M.Super.OpenTelemetry.Activities sends the spans.

A job without a caller uses its job key without hyphens as the trace ID. Turn off **Project
Settings → Super Extensions → Trace ID from job key** for a random ID.

## Control automatic events

Only trusted packages should run in the Robot process. **Project Settings → Super
Extensions → Allowed extension types** accepts exact, case-sensitive full type
names. A blank list permits every valid declaration. If an extension enables
argument capture, all applicable extensions can see the filtered values.

**Volume policy** controls automatic events submitted to Super's sink queues.
On short successful runs, the default keeps the root and up to ten of the
slowest other activities, skipping nested `Sequence` completions. To submit all
eligible events immediately, enter `{"successPercent":100,"exclude":[]}`.
Activity rules and rate limits still apply.

**Capture level override** selects one level for every activity of a run. Leave it
blank for routine runs. Set `SUPER_EXTENSIONS_CAPTURE_LEVEL` for a process, or use an
asset reference, to change the level without publishing.

The intended hosts are Studio Desktop and Robot. Verification covers UiPath CLI
project checks and in-process CoreWF tests. Live host validation is pending.

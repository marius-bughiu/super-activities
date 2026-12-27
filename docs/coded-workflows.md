# Coded workflows

`SuperCode` reports C# code to the same extensions as an activity workflow. Each coded workflow
becomes one run with a start, an outcome and its exception. Steps and scopes inside it become activity
events and [spans](opentelemetry.md). The API is part of `M.Super.Extensions` and has no dependency on
UiPath's coded workflow package.

**No Studio or Robot has run this yet.** The tests compile the [sample](../samples/coded-workflow/README.md)
against `UiPath.CodedWorkflows` 24.10.0 and 26.10.0 and run it with UiPath's own helper classes and a
Robot double. The [live checks](robot-compatibility.md#verify-coded-workflows) are open.

## Add the adapter

Do this once per project. It applies to every coded workflow and coded test case.

1. Install `M.Super.Extensions` or a package that brings it, such as `M.Super.AppInsights.Activities`.
2. Create a code file, for example `SuperAdapter.cs`. UiPath asks for any name except
   `CodedWorkflow.cs`, which Studio generates.
3. Copy [SuperAdapter.cs](../samples/coded-workflow/SuperAdapter.cs). Change its namespace to the one of
   your other coded workflows. Studio derives it from the project name.

```csharp
public partial class CodedWorkflow : IBeforeAfterRun
{
    // Null only when Begin stopped the job.
    protected CodedRun SuperRun { get; private set; } = null!;

    public void Before(BeforeRunContext context) => SuperRun = SuperCode.Begin(
        context.RelativeFilePath, services.Container.Resolve<IExecutorRuntime>(), workflowInstanceId);

    public void After(AfterRunContext context) => SuperRun?.Complete(context.Exception);
}
```

If the project already has a [partial `CodedWorkflow` class with Before and After](https://docs.uipath.com/studio/standalone/2026.10/user-guide/before-and-after-contexts),
add the two calls to it. Begin the run first in `Before` and complete it last in `After`.

The adapter is source code on purpose. A project with XAML files only then needs no coded workflow
package, and you can change the adapter to fit your own `Before` and `After`.

## Add a field to one message

For a message you write in a coded workflow, pass `additionalLogFields` to UiPath's `Log`. Both
[Studio 2024.10](https://docs.uipath.com/studio/standalone/2024.10/user-guide/coded-automations-introduction)
and [Studio 2026.10](https://docs.uipath.com/studio/standalone/2026.10/user-guide/coded-automations-introduction)
document this argument. For example, put this helper in your project's namespace and import
`System.Collections.Generic`. Call `LogValidation()` from the workflow.

```csharp
public partial class CodedWorkflow
{
    protected void LogValidation() =>
        Log("Stage complete", additionalLogFields: new Dictionary<string, object> { ["demoStage"] = "validate" });
}
```

This works independently of the Super adapter. Supply the fields on each call that needs them.
Use fixed, non-sensitive labels. Super's redaction and [Log Message export](logs.md#which-messages-leave)
do not process this call. For XAML workflows, see [custom fields in Robot logs](logs.md#custom-fields-in-robot-logs).

## Use another C# host

Any other program can call `Begin` and `Complete` itself. Without a Robot there is no project to search, so
pass the [extensions](workflow-events.md) that should receive the events. You create them and dispose of them.

```csharp
void Import(string file, params IActivityExtension[] extensions)
{
    using var run = SuperCode.Begin("Import invoices", extensions: extensions);
    try
    {
        SuperCode.Step("Read the invoice", () => Read(file));
        run.Complete();
    }
    catch (Exception error)
    {
        run.Complete(error);
        throw;
    }
}
```

Pass settings as `configuration:` and secrets as `credentials:`. They work like the
[inputs of Super Initialize](configuration.md).

## Report steps, scopes and events

Use the static methods in any class of the project. They find the current run on their own.

```csharp
using (SuperCode.Scope("Post invoices"))
{
    var invoice = SuperCode.Step("Read the invoice", () => Read(path));
    await SuperCode.Step("Post the invoice", () => PostAsync(invoice));
    SuperCode.Track("InvoicePosted", new Dictionary<string, object?> { ["Amount"] = invoice.Amount });
}
```

| Call | Result |
| --- | --- |
| `Step(name, action)` | Runs the code, returns its result and reports its start, duration and outcome. Accepts `Action`, `Func<T>`, `Func<Task>` and `Func<Task<T>>`. |
| `Scope(name)` | Groups everything up to its disposal. Extensions see it in `context.Scope`, like a [Super Scope](super-scope.md). |
| `Track(name, properties)` | Sends a business event to each sink that implements `IRunRecordSink`, currently Application Insights. Returns `false` if none accepted it. |
| `RecordMetric(name, value)`, `IncrementCounter(name)` | Records a [metric of your own](metrics.md#record-your-own-values). Returns `false` if no destination took it. |
| `TryRecordAiCall(call)` | Writes one [audit record of an AI call](ai-audit-records.md#record-a-call-in-code). Returns `false` if no destination accepted it. |
| `SuperCode.Run` | The current run with its [`Context`](run-context.md) and `Status`, or null. |

A step can contain steps and scopes. Work started with `Task.WhenAll`, `Task.Run` or `Parallel` keeps
the step that started it as its parent. Return the task of asynchronous code from the step. Convert a
`ValueTask` with `AsTask()`, otherwise the step ends before the work does.

Your code always runs. When Super is disabled, could not attach or has no open run, the calls add
nothing, `SuperCode.Run` is null and `Track`, `RecordMetric`, `IncrementCounter` and `TryRecordAiCall` return `false`. The project setting **Fail the job if Super can't attach** makes
`Begin` throw a `SuperAttachException`.

## Connect the traces of several systems

A coded run takes part in [trace context](trace-context.md) like a job with Super Initialize. It continues
the trace in the variable `TRACEPARENT` of the job. Otherwise the job key is its trace ID. Pass the run's own
context to the services and jobs that your code calls.

```csharp
if (SuperCode.Run?.TraceParent is { } trace) request.Headers.TryAddWithoutValidation("traceparent", trace);
```

- `TraceState` holds what the caller's tracing systems added. Send it as `tracestate` unless it is null.
- To start another job, pass both as its arguments `in_TraceParent` and `in_TraceState`.
- `Before` cannot read the arguments of the coded workflow, so a run does not continue a trace from them.
  Another C# host passes a received header to `Begin` as `traceParent` and `traceState`.
- There is no counterpart to **Link Trace From Item** yet.

## What extensions receive

The [dispatcher](workflow-attachment.md) handles code like a workflow. It uses the same settings,
[redaction](telemetry-capture.md), [activity rules](activity-rules.md), [volume policy](volume-control.md),
failure limits, sinks and status. Existing extensions need no change.

| Code | Events | Activity type |
| --- | --- | --- |
| `Begin` and `Complete` | `OnRunStarted`, `OnRunCompleted` and a root activity | `Super.Extensions.CodeWorkflow` |
| `Scope` | `OnActivityStarted`, `OnActivityClosed` | `Super.Extensions.CodeScope` |
| `Step` | `OnActivityStarted`, `OnActivityClosed` with `Duration` | `Super.Extensions.CodeStep` |
| An exception | `OnActivityFaulted`, once, for the step where it started | |

- Match steps in rules by display name or by the type names above. Names are filtered before export,
  but `Track` and step names are still text that you choose. Keep data such as customer names out of them.
- The default volume policy sends the root and the ten slowest steps of a short successful run.
- Steps have no captured arguments. Pass values that you want to see to `Track`.
- `Track` adds the workflow instance, trace and job IDs under their [versioned names](telemetry/1.2.0.md),
  whatever the **Use versioned dimensions** setting says.
- The optional Robot, folder, tenant and organization labels of Super Initialize are not available.
- [Super Scope interceptors](super-scope.md) do not run for a coded scope.

### Exceptions

`Step` rethrows the original exception with its stack trace. Asynchronous code puts it in the returned
task, so await that task. It has the same status and exceptions as your own task. If several parts of a
`Task.WhenAll` failed, `await` throws the first one, `Task.Wait` throws all of them, and the step reports
the first failure that no other step reported.

- An exception that ends the run has `Handled = false` and names the step where it started. An exception
  from code outside any step belongs to the run itself.
- An exception is handled when a surrounding step ends without it. When no step surrounds the `catch`,
  only the end of the run shows this, so that a `finally` block is not mistaken for a handler. Put
  a step around the `try` to get the decision earlier. Super keeps 64 open decisions and treats older ones as handled.
- `Parallel`, `Task.Wait` and `Task.Result` wrap the exceptions of their steps in an `AggregateException`.
  Super reports each step that failed, not the wrapper. If the wrapper ends the run, all of them have
  `Handled = false`. This includes a step that only waits for the tasks of other steps. If a task without a
  step failed too, the step around the wait reports a fault of its own. Without such a step the run reports it.
- A step that uses `await` on the task of an earlier step raises the same exception again. Super then reports both
  steps, and only the last one has `Handled = false`. If the first step withholds the message, the other does too.
  This covers every exception of `Task.WhenAll` and all inner exceptions.
- An `AggregateException` that comes from no step is reported without its message, because that text repeats the
  messages of its inner exceptions. Use `await` to get the original one.
- `OperationCanceledException` ends a step or the run as **Canceled** without a fault event. The same applies to
  an `AggregateException` with nothing else, for example from `Task.Wait`. A timeout of `HttpClient`, which
  carries a `TimeoutException`, is a failure. Orchestrator can still show the job as faulted.
- A scope always closes normally, because a `using` statement does not see the exception.

## Limits

- `Before` and `After` do not run for persistent coded workflows (`PersistentCodedWorkflow` in
  `UiPath.CodedWorkflows` 26.10.0). The package's own message says that such a class cannot implement
  `IBeforeAfterRun`. The adapter therefore does not cover them.
- A coded workflow that starts another workflow gets one run for each. All of them share the trace ID of the job
  when the Robot reports a job ID. There is no parent link between the runs.
- Activities that a UiPath service starts, such as `system.CopyFile`, do not appear. Put a step around the call.
- The current run follows the calling code through `AsyncLocal`. If a host does not pass it from `Before`
  to `Execute`, Super uses the only open run of the process. With several open runs the static calls
  then report nothing.
- The static calls also report nothing beside a call to another coded workflow, for example in the other branch of a
  `Task.WhenAll`, until that workflow completes. A host that loses the value makes the called workflow look the same.
- In both cases use `SuperRun` of the adapter, such as `SuperRun.Step("Read the invoice", () => Read(path))`.
  Static calls inside that step find the run again.
- Work that goes on after its run completed is reported to the run that called it, if that one is still open.
- Super does not report steps that an extension runs in its constructor, in a callback or while it is disposed.
- Call `Complete` or dispose the run on every path. A run that is only disposed ends as **Aborted**.

## What the UiPath packages show

This is what the public packages allowed us to check in December 2026, without Studio or a Robot.

| Question | Result | Evidence |
| --- | --- | --- |
| Is the API the same in both releases? | `CodedWorkflowBase`, `IBeforeAfterRun`, `BeforeRunContext`, `AfterRunContext` and the service container have the members that the adapter uses in 24.10.0, 24.10.3 and 26.10.0. There is no 25.x package on the Official feed. | Package metadata, [CodedWorkflowTests](../tests/Super.Extensions.Tests/CodedWorkflowTests.cs) |
| What do the packages target? | `net6.0` and `net6.0-windows7.0`. `UiPath.System.Activities` 24.10.8 and 26.10.2 bring the package to a project. | Package metadata |
| Does `Before` run in the workflow's own instance? | Yes. `workflowInstanceId` equals the ID of the activity that hosts the code. | CodedWorkflowTests |
| Does `After` get the exception? | Yes, the original one, also when `Before` failed. The host then throws it again. | CodedWorkflowTests, separate console run |
| Can code reach the Robot executor? | `services.Container.Resolve<IExecutorRuntime>()` returned the host's service. `IRunningJobInformation`, `TrackingParticipant` and `ActivityContext` returned null. | CodedWorkflowTests, separate console run |
| How does a service run its activity? | It asks the host for an executor with `IWorkflowRuntime.CreateWorkflowExecutor` and calls `BeginExecute` and `EndExecute`. It does not use `WorkflowInvoker` and has no parameter for workflow extensions. | Separate console run with `system.PathExists` and `system.CopyFile` |
| Can the workflow's tracking see that activity? | No record of it reached a tracking participant of the hosting workflow. What the Robot's executor does is unverified. | Separate console run |
| Can a package extend coded workflows? | Yes. The assembly attribute `CodedWorkflowsServiceRegistryAttribute` names a class that adds services, types and namespaces. UiPath's own packages use it. We found it in the XML documentation only, so Super does not depend on it. | Package metadata |

UiPath documents [Before and After](https://docs.uipath.com/studio/standalone/2026.10/user-guide/before-and-after-contexts),
the [structure of coded workflows](https://docs.uipath.com/studio/standalone/2026.10/user-guide/coded-workflow)
and [custom services](https://docs.uipath.com/studio/standalone/2026.10/user-guide/registering-custom-services).
Its page on [Robot tracing](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/tracing-and-data-controls)
does not mention coded workflows.

Unverified until the [live checks](robot-compatibility.md#verify-coded-workflows) are done:

- Studio compiles the adapter, including the reference to `IExecutorRuntime`.
- The Robot resolves `IExecutorRuntime` for a coded workflow and reports the job and the project folder.
- The current run reaches `Execute`, also in an asynchronous coded workflow and in one that another coded workflow calls.
- `After` runs when a job is stopped, and what its exception is.

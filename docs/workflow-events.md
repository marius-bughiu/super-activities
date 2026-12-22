# Observing workflow events

Implement [IWorkflowEventExtension](../src/Super.Extensions/IWorkflowEventExtension.cs) to observe
events beyond individual activity state changes. Choose your categories once per run.
This self-hosted example records the outcome and the type of each fault without storing
exception messages or activity arguments.

```csharp
using System.Activities;
using System.Activities.Statements;
using Super.Extensions;

var audit = new Audit();
var root = new Sequence();
new WorkflowInvoker(root).UseSuperExtensions(root, [audit]).Invoke();
Console.WriteLine(audit.Outcome); // Closed

public sealed class Audit : IWorkflowEventExtension
{
    public string Name => "Audit";
    public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle | WorkflowEvents.Faults;
    public RunOutcome? Outcome { get; private set; }
    public List<string> FaultTypes { get; } = new();

    public void OnRunCompleted(RunCompletedEvent e) => Outcome = e.Outcome;
    public void OnActivityFaulted(ActivityFaultEvent e) => FaultTypes.Add(e.Exception.TypeName);
    public bool AppliesTo(Activity activity) => false;
    public void OnBeforeExecute(ExtensionExecutionContext context) { }
    public void OnAfterExecute(ExtensionExecutionContext context) { }
}
```

In Studio, follow the [project discovery instructions](../README.md#how-super-finds-extensions).
For this example, select **Run lifecycle** and **Activity faults** under **Additional events**
on Super Initialize. This is a literal selection on the workflow definition. Its XAML value
is `AdditionalEvents="Lifecycle, Faults"`. Existing activity-only extensions need no selection.

| Selection | Subscription | Callbacks |
| --- | --- | --- |
| Run lifecycle | `Lifecycle` | `OnRunStarted`, `OnPersisted`, `OnUnloaded`, `OnResumed`, `OnRunCompleted` |
| Activity faults | `Faults` | `OnActivityFaulted` |
| Activity hierarchy | `Hierarchy` | `OnActivityScheduled` and parent information on activity callbacks |
| Bookmark resumptions | `Bookmarks` | `OnBookmarkResumed` with the name and owner, excluding the payload |
| Cancellation requests | `Cancellation` | `OnCancelRequested` with the target and optional parent |

These are workflow-wide callbacks. `AppliesTo` only filters the original before and after
activity callbacks. The same [failure threshold](../README.md#what-happens-if-initialization-or-an-extension-fails)
protects other listeners when a callback throws. Keep callbacks short. Each workflow event
provides a [run snapshot](run-context.md), the original UTC `EventTime` and `RecordNumber`.

## Tracking profile

CoreWF can [compile and cache a profile](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Tracking/RuntimeTrackingProfile.cs#L494-L540)
before Super Initialize executes. Super combines registered subscriptions and literal selections
across the definition at that point. Each combination has a distinct, reusable profile name.
Extensions discovered later receive only their requested categories within this selection.
If a category is missing, the log names the extension and the missing selection. Add it and
start a new run. Select only what you use, since the runtime collects every selected category.

All profiles observe activity states and the persistence, unload and abort records needed
for [resource cleanup](workflow-attachment.md#persistence). Other queries depend on the
requested categories. For example, lifecycle consumes the unhandled-exception state to classify
termination but skips propagation details unless someone requests faults.
[Implementation visibility](https://learn.microsoft.com/en-us/dotnet/framework/windows-workflow-foundation/tracking-profiles)
is `All` with or without capture. No query requests variables or argument values. After binding,
the dispatcher can read live arguments under the [capture policy](telemetry-capture.md).

## States and hierarchy

Use `context.ActivityState` for `Executing`, `Closed`, `Canceled` and `Faulted`. For an
unrecognized value the enum is `Unknown` and `context.State` still holds the original string.
Scheduling records identify the child by activity **instance** ID. Two loop iterations can
share a definition ID and have different parents. The root has depth zero. Without a recorded
schedule, `ParentInstanceId` and `Depth` can be null. After a reload CoreWF can report a
new child's parent ID without replaying the parent's earlier schedule. Depth then stays unknown.

One workflow instance can start, persist, unload and later resume on a different host.
Persistence and unload callbacks describe requests that precede the store write. A failed
write can leave the original application running. Loading does not generate another start.
An in-memory bookmark resumption can occur without a workflow reload.

## Faults

CoreWF [reports each propagation step](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Runtime/ActivityExecutor.cs#L1426-L1448).
A candidate handler can decline an exception or rethrow it. Super follows the original source
instance until a handler closes, an unhandled record arrives or the workflow ends.
The callback carries the first propagation time and number, so it can arrive after newer
activity records. `Handled` describes the observed handling decision. At completion a pending
fault with a remaining handler and no unhandled record is treated as handled.
The original exception instance never enters a callback. `Exception` is a filtered snapshot
with type name and optional message. `UiPath.Core.BusinessRuleException` and its subclasses
are `Business`. Other exceptions are `System`.

Super omits messages before binding, for excluded, private or unmapped sources and for
sensitive exception types. [Filtering](telemetry-capture.md) can miss sensitive plain text.
Prefer counts and type names. Avoid exporting messages without a separate data review.
[OpenTelemetry's exception guidance](https://opentelemetry.io/docs/specs/semconv/exceptions/exceptions-logs/)
also flags message content as potentially sensitive.

Successful completion maps to `Closed`. CoreWF reports `Terminated` for both an explicit
termination and a failure after an unhandled exception. Only the latter maps to `Faulted`.
Cancellation and abort keep their own outcomes. If the runtime stops before it flushes a
terminal record, no completion is inferred. Unresolved faults are held in memory only.

The [profile tests](../tests/Super.Extensions.Tests/WorkflowProfileTests.cs),
[lifecycle tests](../tests/Super.Extensions.Tests/WorkflowLifecycleTests.cs) and
[fault tests](../tests/Super.Extensions.Tests/WorkflowFaultTests.cs) exercise CoreWF.
Check the [Robot matrix](robot-compatibility.md#live-robot-matrix) for desktop and executor validation.

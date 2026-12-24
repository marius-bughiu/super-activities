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

These are workflow-wide callbacks. `AppliesTo` only filters `OnActivityStarted` and
`OnActivityClosed`. An observer can omit both activity callbacks. The same [failure threshold](../README.md#what-happens-if-initialization-or-an-extension-fails)
protects other listeners when a callback throws. Keep callbacks short. Each workflow event
provides a [run snapshot](run-context.md), the original UTC `EventTime` and `RecordNumber`.

## Tracking profile

CoreWF can [compile and cache a profile](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Tracking/RuntimeTrackingProfile.cs#L494-L540)
before Super Initialize executes. Super combines registered subscriptions and literal selections
across the definition at that point. Each combination has a distinct, reusable profile name.
Extensions discovered later receive only their requested categories within this selection.
If a category is missing, the log names the extension and the missing selection. Add it and
start a new run. Select only what you use, since the runtime collects every selected category.

All profiles observe activity states, persistence, unload, unhandled exceptions and the workflow
outcome for [resource cleanup](workflow-attachment.md#persistence). This releases discovered extensions
even when the host tracks only a subtree. Public lifecycle callbacks still require `Lifecycle`.
When a workflow includes [Super Scope](super-scope.md) children, the dispatcher also collects
schedule records internally to populate `ExtensionExecutionContext.Scope`. Public scheduling
callbacks and parent and depth fields still require a hierarchy subscription.
In a workflow with [Link Trace From Item](trace-context.md#connect-queue-items) or an activity for
[custom spans](custom-spans.md#faults-and-nesting-without-a-selection) it also collects schedule and
fault records. Only trace exporters and the run summary receive them without a selection.
Other queries depend on the requested categories. For example, the unhandled-exception state
classifies the outcome of every run, but propagation details need a request for faults.
[Implementation visibility](https://learn.microsoft.com/en-us/dotnet/framework/windows-workflow-foundation/tracking-profiles)
is `All` with or without capture. No query requests variables or argument values. After binding,
the dispatcher reads eligible arguments on demand and applies the [capture policy](telemetry-capture.md).
Activity callbacks receive a read-only dictionary of filtered strings. Activity display names,
milestones and bookmark names also pass through the [redaction policy](redaction-policy.md).
Use non-sensitive labels and install only trusted extensions. Their code can still inspect
workflow definitions and [run metadata](run-context.md).

## Timing and order

Use the [activity context](../src/Super.Extensions/ExtensionExecutionContext.cs) to read
`EventTime` (UTC), `RecordNumber` and `Duration` (nullable `TimeSpan`). A completion observer
can inspect the milliseconds directly.

```csharp
public void OnActivityClosed(ExtensionExecutionContext context)
{
    if (context.Duration is not { } elapsed) return;
    Console.WriteLine($"{context.EventTime:O} #{context.RecordNumber} {elapsed.TotalMilliseconds:F1} ms");
}
```

CoreWF [timestamps records when it creates them](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Tracking/TrackingRecord.cs#L22-L36)
and [numbers them as it queues them](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Tracking/TrackingProvider.cs#L55-L68).
The Executing record triggers `OnActivityStarted` when delivered. Even a synchronous activity
can finish its work before this callback. `OnActivityClosed` receives Closed, Faulted and Canceled
records. The dispatcher subtracts the matching activity instance's start time from its terminal
time. This includes time spent waiting. Callback delays and replay do not change the calculation.

- A start record has no duration. A missing start, an earlier execution before unload, or a
  backwards clock change also gives null. Equal timestamps yield zero.
- Each dispatcher keeps up to 4,096 active start times. At capacity, it warns once and keeps
  existing entries. New activities still receive callbacks. Terminal records free their slots.
  The map is cleared on workflow root completion and disposal. A host can track just a
  subtree, in which case overlapping instances keep their own start times.
- Within a workflow instance, callbacks follow [record number](https://learn.microsoft.com/en-us/dotnet/api/system.activities.tracking.trackingrecord.recordnumber)
  order, including [early replay](workflow-attachment.md#initial-execution). Filtering can
  leave gaps. Several callbacks can share a number when one record settles a fault and
  closes an activity. Compare record numbers for delivery order even if wall clocks tie.
- The [volume policy](volume-control.md) can hold automatic events after their callbacks
  return. Track Event submits independently, so an explicit event can arrive before an
  earlier completion. Use the original event timestamps when inspecting the exported timeline.

### Migrating callbacks

Replace `OnBeforeExecute` with `OnActivityStarted` and `OnAfterExecute` with
`OnActivityClosed`. The two obsolete methods will remain available through at least the
next minor release. A legacy implementation still receives both events. When both pairs
are present, Super calls only the new pair. Old callers can also invoke new implementations.
C# reports [CS0618](https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/cs0618)
when calling an obsolete interface method. Implementing its signature alone can compile silently.

See the [raw record comparisons](../tests/Super.Extensions.Tests/ActivityTimingTests.cs)
and [10,000-iteration loop and capacity tests](../tests/Super.Extensions.Tests/StartTimeCapacityTests.cs).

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
In `OnResumed`, `e.Run.Segment`, `SegmentId` and `PreviousSegmentId` connect the new part with the
[one that was unloaded](workflow-attachment.md#segments).
An in-memory bookmark resumption can occur without a workflow reload.

## Faults

CoreWF [reports each propagation step](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Runtime/ActivityExecutor.cs#L1426-L1448).
A candidate handler can decline an exception or rethrow it. Super follows the original source
instance until its handler ends or receives another fault, an unhandled record arrives or the
workflow ends. A retry scope therefore settles each failed attempt when the next one fails.
The callback retains the first propagation's `EventTime` and `FirstPropagationRecordNumber`.
Its `DecisionTime` and `RecordNumber` identify the record that confirmed the outcome, so
activity callbacks inside a catch block can be delivered immediately. `Handled` describes the
observed handling decision. A fault that no other handler and no unhandled record followed is
treated as handled, even if its Catch threw another exception. That exception is a fault of its own.
The original exception instance never enters a callback. `Exception` is a filtered snapshot
with type name and optional message. `UiPath.Core.BusinessRuleException` and its subclasses
are `Business`. Other exceptions are `System`.

Fault messages are independent of argument capture and per-activity argument lists.
Super omits them before binding, for excluded, private or unmapped sources, for activities
and expressions covered by `ISuppressArgumentCapture` and for sensitive exception types.
If the catch handler binds a new configuration before delivery, the fault retains its
type and outcome and loses the earlier message. Add `ExceptionMessage` to
**Project Settings → Super Extensions → More sensitive names** to suppress all fault messages.
For eligible messages, Super applies the run's [redaction policy](redaction-policy.md) before
retaining the fault snapshot. Detectors can miss sensitive plain text. Prefer counts and type
names. Avoid exporting messages without a separate data review.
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

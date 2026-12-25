# Check a workflow step before it starts

Use **Super Scope** from `M.Super.Extensions` when an extension needs to stop a
specific step before it evaluates its arguments, or measure work up to completion.
For [ordinary observation](workflow-events.md), keep using tracking callbacks.
`OnActivityStarted` can arrive after a child has already written a file.

## Place a scope

1. Install the trusted interceptor package directly in the project. Its assembly
   declares its implementation with `SuperExtensionAttribute`. Keep **Super Initialize**
   first in the entry point. For a self-hosted run, pass the interceptor to
   `UseSuperExtensions` before invoking the workflow.
2. Check the [extension inventory](diagnostics.md). If a check is mandatory, read
   **Get Super Status** before entering the scope and stop the workflow if attachment
   or configuration failed, the expected type is missing or it appears in
   `DisabledExtensions`. Repeat the check after a reload.
3. Insert a **Try Catch**, put **Super Scope** in its Try branch and put the steps
   to check directly in **Activities**. Catch `Super.Extensions.SuperPolicyViolationException`.
   Its `ChildId` is the definition ID of the blocked child. Earlier steps keep their
   effects. A catch handler can record a decision, compensate or end the job.

**Without registered interceptors, every step runs normally.** An empty scope
does nothing. Missing packages, an allow-list, failed initialization or the
[operations switches](configuration.md) can leave a job without a policy.
A workflow without Super Initialize asks no interceptor, unless it has
[attached by itself](workflow-attachment.md#attach-without-super-initialize) before the step.
Adding this activity alone cannot enforce an organization-wide restriction.
Keep credentials and sensitive data out of display names. An interceptor has the
same process access as other trusted activities.

## Write a policy

Reference `M.Super.Extensions` and the [host libraries](../src/Super.Extensions/README.md#write-an-extension).
This example blocks direct Write Line steps and times Delay steps without logging inputs.

```csharp
using System;
using System.Activities.Statements;
using Super.Extensions;

[assembly: SuperExtension(typeof(Example.StepPolicy))]

namespace Example;

public sealed class StepPolicy : ISuperScopeInterceptor
{
    public string Name => "example.step-policy";

    public SuperScopeDecision BeforeSchedule(SuperScopeContext child)
    {
        if (child.ChildType == typeof(WriteLine)) return SuperScopeDecision.Deny;
        if (child.ChildType != typeof(Delay)) return SuperScopeDecision.Allow;

        return SuperScopeDecision.Wrap(result =>
        {
            Console.WriteLine($"{child.Scope.InstanceId} {child.ChildId} " +
                $"{result.Outcome} {result.Duration.TotalMilliseconds:F1} ms");
            return SuperScopeAction.Continue;
        });
    }
}
```

The check receives the [run](run-context.md), enclosing scope, child definition ID,
CLR type, [filtered display name](redaction-policy.md) and one-based attempt number.
It has no argument values or live activity instance. The detectors recognize specific
formats. An arbitrary bearer string in a label can pass through unchanged. Use types
and controlled configuration for decisions. Workflow-supplied names and labels can
change. Treat the definition ID as local to that workflow version.

Use a closure to associate approved metadata with a single attempt. A host can
reuse one policy across concurrent jobs and a Parallel For Each can execute the same
definition more than once. Keep callbacks synchronous, bounded and free of blocking I/O.
An interceptor receives no ordinary tracking callbacks by default. Implement
`AppliesTo` separately to opt in to observing activities, including outside a scope.

## Order and failure behavior

Super checks the current registration list before **each direct child**. Host
instances run in their supplied order, followed by discovered policies in registry
order. Use distinct extension names. If checks A and B both wrap a nested scope
containing a single Delay, the order is

```text
A enters nested scope
  B enters nested scope
    A enters Delay
      B enters Delay
        Delay runs and resumes
      B leaves Delay
    A leaves Delay
  B leaves nested scope
A leaves nested scope
```

A Sequence or Parallel inside a scope is a single direct child. Its own children
are scheduled by that container. Add a nested Super Scope inside each branch
where individual checks are needed. See the [XAML example](../src/Super.Extensions/Documentation/activities/SuperScope.md).

- **Allow** advances to the next check. **Deny** stops immediately. Later checks
  do not run. Earlier wrappers unwind in reverse order with `Denied` and zero duration.
  A null result, an ordinary check exception or a suspended or circuit-broken
  registered policy also denies permission. The denial omits check exception details.
- **Wrap** receives one result per attempt. A monotonic clock starts after all
  checks and just before scheduling. It includes argument evaluation and asynchronous
  waits. An escaping child fault reaches the wrappers before the enclosing Catch.
  They receive its CLR type without the error object or message. A fault handled
  entirely inside the child never reaches the scope.
- Return **Continue** to leave the outcome unchanged. Any wrapper can request
  **Retry** on a fault. Super cancels the failed child, waits for completion and
  reruns all checks for that child. It allows **three attempts per child per scope
  execution**, with no wait between them. Never retry a non-idempotent step.
  A retried container repeats its whole subtree. Three attempts at each of two
  levels can run an inner step nine times. Use [Retry With Backoff](../src/Super.Activities/Documentation/activities/RetryWithBackoff.md)
  for delayed retries or a deadline.
- Cancellation, abort and direct policy violations cannot request another attempt.
  An ordinary wrapper failure or invalid response also suppresses retry. The other
  wrappers still finish. Super counts check and wrapper failures in `ExtensionErrors`
  and uses the [callback failure threshold](diagnostics.md) and `SUPER-D005` warnings.
  An explicit denial is a valid policy decision. A process kill can prevent cleanup.
- A live wrapper holds a [NoPersistHandle](https://learn.microsoft.com/en-us/dotnet/api/system.activities.nopersisthandle).
  Keep persistent waits outside wrapped work. An allowed child can persist.
  The resumed host supplies its own interceptors for subsequent children.
  If the host permits exception persistence, a typed Catch can unload at a
  bookmark and still read the denied `ChildId` after reload.

## Test the failure path

[Inject Fault](testing-activities.md#test-a-failure) throws an exception inside a scope in test runs. It is an ordinary
step, so Catch blocks, retries and extensions see the failure like a real one.

## Find the enclosing scope

In an activity, call `SuperExtensions.ScopeForRun(context)`. Follow `Parent` to
the next outer scope. Compare `InstanceId` within the same workflow instance.
CoreWF manages this chain as an [execution property](https://learn.microsoft.com/en-us/dotnet/framework/windows-workflow-foundation/workflow-execution-properties).
It continues through ordinary containers and ends when the scope exits.

In tracking callbacks, use `ExtensionExecutionContext.Scope`. CoreWF
[cleans up execution properties before flushing tracking](https://github.com/UiPath/CoreWF/blob/afc82106aab2c32d0090a5604859b59319256012/src/UiPath.Workflow.Runtime/Runtime/ActivityExecutor.cs#L1543-L1657).
For definitions containing scope children, the dispatcher therefore follows
scheduled instance IDs. This adds an internal scheduling query. Public hierarchy
events still require a subscription. Late attachment, dropped early records or
reload can leave the chain incomplete. A null scope means outside a scope or unknown.
Never make a policy decision from a tracking callback.

Super Scope itself sends no telemetry. Existing observers can still report
its normal workflow records. The [paired benchmark](../bench/README.md)
compares 100 direct children with Sequence without an attached observer.
See the [policy tests](../tests/Super.Extensions.Tests/SuperScopeTests.cs),
[parallel tracking tests](../tests/Super.Extensions.Tests/SuperScopeTrackingTests.cs)
and [persistence tests](../tests/Super.Extensions.Tests/SuperScopePersistenceTests.cs).
Studio drag-and-drop and live Robot behavior still require [desktop verification](robot-compatibility.md).

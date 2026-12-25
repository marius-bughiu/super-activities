## Placement

Put a repeatable step in **Body**. For example, try reading a report from a file
share with **Retry on** set to `System.IO.IOException`. Set **Maximum attempts**
to 4, **Initial delay** to one second and **Maximum delay** to five seconds.
With **Exponential** backoff the four reads have waits of 1, 2 and 4 seconds
between them. A successful read ends the scope immediately.

Keep writes, payments and messages outside the scope unless repeating them is
safe. Use HTTP Request's built-in retry policy for HTTP calls. Stacking policies
can multiply requests. No Super Initialize or project settings are required.

## What gets repeated

- Each attempt gets fresh variables inside Body. Variables declared outside
  retain their values. An error handled inside Body counts as success.
- **Condition** runs after each successful body. Leave it empty to accept
  success, or supply a Boolean activity that must return true. False consumes
  an attempt. A thrown condition error uses the same filters as a body error.
- **Before retry** runs once before each planned wait. Use it to close a
  session or undo partial work. Its own errors propagate immediately.
- **Fixed** uses the initial delay every time. **Exponential** doubles each
  wait. **Decorrelated jitter** chooses a random duration between the initial
  delay and three times the previous wait, starting with the initial delay
  as the previous wait. All three cap the wait at **Maximum delay**.
  Keep both delays nonnegative and the maximum at least as large as the
  initial delay. Jitter requires a positive initial delay.

## Failures and cancellation

**Maximum attempts** includes the first run and must be at least one.
Use case-sensitive, fully qualified exception names in **Retry on** and
**Never retry on**. Separate names with commas or new lines. Matching
includes base classes, inner exceptions and all causes in an aggregate.
Any exclusion overrides an allowed match. An empty allow-list accepts every
eligible failure. Cancellation exceptions, fatal errors such as running out of
memory and the exact type `Super.Coordination.Activities.CircuitOpenException`
never trigger retries. [Circuit Breaker Scope](https://github.com/marius-bughiu/super-activities/blob/main/docs/resilience.md)
of `M.Super.Coordination.Activities` throws the last one while a system is down.
**Stop on business exception** defaults to true for
`UiPath.Core.BusinessRuleException` and its subclasses, and for the
`Super.Activities.DataValidationException` of the validation activities.

Set **Deadline** to a positive duration to bound work, conditions, cleanup
and waits together. Zero disables it. A wait must fit in the remaining
time both before and after cleanup. Expiry cancels active work and reports
the latest error, or a timeout if no error occurred. Workflow cancellation also
cancels a pending delay. Cancellation is cooperative. A blocking call can
overrun the deadline, so configure its own timeout. The scope prevents
persistence while running. In an Orchestration Process, use it in Main
only inside a **No Persist Scope**.

Orchestrator's graceful **Stop** sends a request. To respond while waiting,
use **Parallel** with its completion condition set to true. Put the retry
scope in one branch. In the other, loop with a short Delay and UiPath's
**Should Stop** until it returns true. Completion of either branch cancels
the other. Have the surrounding workflow finish safely on a stop request.

By default, an enclosing Try Catch receives the original final error.
Exhausting attempts on a false condition raises `System.TimeoutException`.
**Continue on error** suppresses final body, condition and timeout errors.
It does not suppress job cancellation, configuration or cleanup failures.
**Attempts** counts body starts. **Last exception** retains the most recent
exception even after a later success. It can contain sensitive data. Avoid
logging it and use a separate success flag if suppressing failures.

Each scheduled wait emits a Robot warning where supported. The
`Super.Activities` ActivitySource emits a `retry` event on a
`RetryWithBackoff` span for subscribed listeners. The event records
`retry.attempt`, `retry.delay_ms`, `retry.strategy` and `retry.reason`.
The meter of the same name counts `super.activities.retries` by strategy
and reason. These signals omit exception messages and workflow data.

## Minimal XAML

Replace the empty Sequence with the step to retry.

```xml
<super:RetryWithBackoff
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Activities;assembly=Super.Activities"
    RetryOn="System.IO.IOException" MaxAttempts="4" MaxDelay="00:00:05">
  <super:RetryWithBackoff.Body>
    <ActivityAction>
      <Sequence DisplayName="Read report" />
    </ActivityAction>
  </super:RetryWithBackoff.Body>
</super:RetryWithBackoff>
```

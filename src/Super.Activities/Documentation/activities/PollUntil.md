## Placement

Use this scope to wait for something outside the workflow, such as a file or a
remote job. Put the steps that read the current state in **Body**. Set **Value**
to what they found, usually a variable declared outside the scope. Set
**Condition** to a Boolean expression that is true once the wait is over.

The scope is generic. Set its type argument `T` to the type of **Value**. The
registered default is `String`. **Result** returns the same type.

For a remote job, the body requests the job, **Value** is its status and
**Condition** accepts every final status. Test **Result** after the scope, since
a failed job also ends the wait. Set **Timeout** to 10 minutes and **Maximum
delay** to 30 seconds. The checks then start after 0, 1, 3, 7, 15, 31 and 61
seconds, and every 30 seconds after that. The repository has complete samples for
[a file](https://github.com/marius-bughiu/super-activities/tree/main/samples/poll-file)
and [an API job](https://github.com/marius-bughiu/super-activities/tree/main/samples/poll-api-job).

The body can run many times. Keep writes, payments and messages outside it. Use
[Retry With Backoff](RetryWithBackoff.md) for a step that is expected to work the
first time. No Super Initialize or project settings are required.

## What one check does

1. The body runs with fresh variables. Variables declared outside keep their
   values.
2. **Value** is evaluated and copied to **Result**.
3. **Condition** is evaluated. It can read the variable bound to **Result**.
   True ends the scope. False starts a wait before the next check.

The first check starts immediately. **Attempts** counts how often the body
started. **Strategy** and **Maximum delay** work as in Retry With Backoff.
**Initial delay** must be positive for every strategy.

## Timeout

**Timeout** covers all checks and waits and must be positive. The last wait is
cut to the remaining time and no check starts after it. A change during that
last wait goes unnoticed. Keep **Maximum delay** well below the timeout to make
that gap short.

A running check is never stopped. The scope can end later than the timeout by
the length of one check, and that check can still meet the condition. Set a
timeout on the HTTP, file or UI activity in the body as well.

At the timeout the scope raises `System.TimeoutException`. The message names the
timeout, the number of attempts and the type of the last value. An enclosing Try
Catch can read **Result**, **Attempts**, **Elapsed** and **Timed out**. **Elapsed**
is then never below the timeout. Turn **Throw on timeout** off to continue without
an error. Then check **Timed out** before using **Result**.

Error messages reach the Robot and Orchestrator logs. A status or response can
contain a token or personal data, so the message leaves out the last value.
**Include last value** adds it. Numbers, dates, Booleans, enums, GUIDs and text
are printed. Text is cut after 200 characters and stays on one line. Secure
strings, credentials, collections and all other types are named by type only.

## Errors and cancellation

An error in the body, **Value** or **Condition** ends the scope and reaches the
enclosing Try Catch unchanged. List the errors that mean "not ready yet" in
**Not ready on**, for example `System.IO.IOException` for a file that is missing
or locked. Use case-sensitive, fully qualified names separated by commas,
semicolons or new lines. Matching includes base classes, inner exceptions and
all causes in an aggregate. The most recent listed error becomes the inner
exception of the timeout error. Its message is not shortened and can contain
paths or other details.

Business rule exceptions, the `Super.Activities.DataValidationException` of the
validation activities, cancellation exceptions, fatal errors such as running out of
memory and the exact type `Super.Coordination.Activities.CircuitOpenException` always
end the scope, even if a listed type matches.

A request timeout in .NET's `HttpClient` is a cancellation exception. **HTTP
Request** in UiPath.WebAPI.Activities 2.5.3 raises it inside a
`System.AggregateException`, even with **Continue on error** on. If the next check
should still run, catch it in the body and raise a listed error, as the API job
sample does. Leave out the original as inner exception, because it would end the
scope as well.

Workflow cancellation ends a wait without another check. If a step fails after the
cancellation, the scope still ends as canceled. Only business rule exceptions and
fatal errors are raised then, and the workflow engine aborts the whole workflow. The
engine also aborts it if a step fails inside a Try Catch or because it is canceled
itself, with or without this scope. HTTP Request 2.5.3 fails that way if it is
canceled during a request.

Orchestrator's graceful **Stop** only sends a request. To respond to it, put the
scope in **Parallel** next to a loop with UiPath's **Should Stop**, as described
for [Retry With Backoff](RetryWithBackoff.md#failures-and-cancellation).

The scope prevents persistence while running. In an Orchestration Process, use
it in Main only inside a **No Persist Scope**. For waits of many hours or days,
use UiPath's persistence activities. They release the Robot while the job is
suspended.

## Diagnostics

Each wait writes a Verbose line to the Robot log where supported. The
`Super.Activities` ActivitySource emits a `poll` event on a `PollUntil` span for
subscribed listeners. The event records `poll.attempt`, `poll.delay_ms`,
`poll.strategy` and `poll.reason`. The reason is `condition` or `exception`.
The meter of the same name counts `super.activities.polls` by strategy and
reason. These signals omit the value and exception messages.

## Minimal XAML

Replace the empty Sequence with the steps that read the status into a variable.
Replace the two literals with expressions such as `status` and
`status = "Successful"`.

```xml
<super:PollUntil x:TypeArguments="x:String"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Activities;assembly=Super.Activities"
    Timeout="00:10:00" MaxDelay="00:00:30">
  <super:PollUntil.Body>
    <ActivityAction>
      <Sequence DisplayName="Read the job status" />
    </ActivityAction>
  </super:PollUntil.Body>
  <super:PollUntil.Value>
    <Literal x:TypeArguments="x:String" Value="Successful" />
  </super:PollUntil.Value>
  <super:PollUntil.Condition>
    <Literal x:TypeArguments="x:Boolean" Value="True" />
  </super:PollUntil.Condition>
</super:PollUntil>
```

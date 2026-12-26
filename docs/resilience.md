# Rate limits and circuit breakers between robots

Several robots often call the same system. Together they can exceed its rate limit, and when it is
down each of them finds out for itself. These activities of
[M.Super.Coordination.Activities](../src/Super.Coordination.Activities/README.md) let all jobs act on
one shared state.

| Activity | Use it to |
| --- | --- |
| **Rate Limit Scope** | Start a call only as often as the system allows, counted over all jobs. |
| **Circuit Breaker Scope** | Stop calling a system for a while after it failed several times in any job. |
| **Get Circuit State** | See whether a circuit is open before you prepare a call. |
| **Reset Circuit** | Close a circuit after somebody repaired the system. |

The [tests](../tests/Super.Coordination.Activities.Tests/BackendTests.cs) run several processes against
SQL Server, PostgreSQL, Redis and Valkey. Runs on a licensed Robot and in Studio are
[still open](robot-compatibility.md#check-the-coordination-activities).

## Choose where the state lives

**Shared by** has two values.

- **All jobs** keeps the state on a server. All jobs that use the same server, database and
  **Resource** share it.
- **This job** keeps the state in memory and needs no server or connection string. It covers all loops
  and files of one job, but not an [isolated file](https://docs.uipath.com/activities/other/latest/workflow/invoke-workflow-file),
  which runs in another process. The state ends with the process of the job. If the host reports no job ID,
  all workflows in the process share the state.

| Provider | Rate limits and circuits | Needs |
| --- | --- | --- |
| Redis or Valkey | Yes | [Version 5 or later](coordination.md#redis-or-valkey) and the eviction policy `noeviction` |
| SQL Server | Yes | Version [2016 or later](https://learn.microsoft.com/en-us/sql/t-sql/functions/datediff-big-transact-sql), Azure SQL Database and [the table](run-once.md#prepare-the-server) |
| PostgreSQL | Yes | [The table](run-once.md#prepare-the-server) |
| Azure Blob | No | One change would take several requests, and nothing would delete old state. Validation rejects this provider. |

[Choose a server](coordination.md#choose-a-server) explains the connection strings and drivers. The table is the
same one that Run Once uses. If you created it for an earlier activity, you need no new script.

Every decision uses the clock of the server, so the clocks of the robots do not matter. If somebody
changes the server's clock, permits and breaks end earlier or later. A server that loses its data, such as a Redis
without persistence, starts again with a full set of permits and closed circuits.

## Limit the rate of calls

1. Add **Rate Limit Scope** and set **Resource** to a name for the limit, such as `invoices/api`.
2. Set **Permits** and **Interval** to what the system allows, for example 10 permits per minute.
3. Put the call into **Body**. Prepare its data before the scope, because the permit counts from the start
   of the body.

Use the same values in every workflow. The server does not know them, so each job applies its own.

The limit works like a bucket that holds up to **Burst** permits. Each body takes one. Permits come back
one by one, here one every six seconds, until the bucket is full. After a quiet time ten bodies can
therefore start at once, followed by one every six seconds. In the first five minutes that makes 60.

> A burst plus the permits that come back can exceed a strict quota in one interval. In this example 19
> bodies can start within the first minute. If the system counts strictly, set **Burst** to 1. The server then spaces
> the start times evenly. You can also lower **Permits**. Leave a margin, because
> [a slow answer can move a start](#when-a-start-is-late).

### Waiting for a permit

A job asks the server once and gets its own start time, in the order of the requests. It then closes the
connection and sleeps until that time. Nobody polls, and no job can overtake or starve another one.
When a job has to wait it writes one line to the job log.

- If the start time is further away than **Wait timeout**, the scope throws `RateLimitExceededException`
  at once and takes no permit. Its property `RetryAfter` tells when the next one is free. The default is five
  minutes. Zero never waits. Use the same value in all jobs. A job with a short wait can be refused again and again
  while others with a longer one book the next permits.
- A canceled job stops waiting at once. Its start time stays reserved, because others may already wait
  behind it. The limit is then used less than it could be, but never exceeded.
- A permit is never returned, not even after a failed body. The system may have counted the call.
- If the server is not reachable, the scope throws `CoordinationStoreException` and the body does not run. The
  limit is not ignored silently. Catch the exception if a call without the limit is better than none.

The scope counts starts and not the calls inside. A body with three requests needs three scopes, or a limit
that is three times lower. A rate limit does not cap how many bodies run at the same time. Use a
[Semaphore Scope](coordination.md#limit-the-number-of-jobs) for that.

### When a start is late

The server spaces the start times. It cannot see when a body really starts. A slow answer or a busy robot can start a body
later than its time, but never earlier. The late body can then start close to the next one, or even after it. With one permit
per second, a body that is 1.5 seconds late starts half a second after the next body.

The scope does not refuse a late permit. The same delay can also happen after the last check, or on the way to the
system. All bodies together still get no more permits than the limit allows. If the system counts strictly, set
**Permits** a little lower than its limit.

## Stop calling a broken system

1. Add **Circuit Breaker Scope** and set **Resource** to a name for the system. Use one circuit for things
   that fail together, for example one per host.
2. Put the call into **Body**, with nothing that can fail for other reasons.
3. Make sure that a failed call [throws an exception](#combine-with-http-request). The scope sees nothing else.

| State | What happens | It ends |
| --- | --- | --- |
| Closed | Every body runs. | When **Failure threshold** bodies fail within **Failure window**, in all jobs together. The defaults are 5 and one minute. |
| Open | No body runs. The scope throws `CircuitOpenException` at once. | After **Break duration**, one minute by default. |
| Half-open | One job runs its body as a test. The others still get `CircuitOpenException`. | A successful test closes the circuit for all jobs. A failed one starts a new break. |

Bodies that were already running when the circuit opens continue. Their failures do not make the break longer. A
body that still waits in a [Rate Limit Scope](#combine-the-scopes) does not start its call.

`CircuitOpenException` has a property `RetryAfter` with the time until the next attempt makes sense. In a queue
process, catch the exception, use [Postpone Transaction Item](https://docs.uipath.com/activities/other/latest/workflow/postpone-transaction-item) and stop taking new items for that time. The message
contains the activity name, a short hash and the time.

### Which failures count

By default an exception counts if it can come from the called system. These do not count.

- A cancellation, unless a `TimeoutException` is among its inner exceptions. `HttpClient`
  reports its own time limit in this form.
- `UiPath.Core.BusinessRuleException` and `Super.Activities.DataValidationException`, with their subclasses.
- Exceptions of this package, for example from a Rate Limit Scope in the body or when the coordination
  server fails.

Inner exceptions and all causes in an aggregate are examined too. To decide for yourself, list full type names in
**Count on**, for example `System.Net.Http.HttpRequestException`. Only these and their subclasses then count.
**Never count on** excludes types and overrides everything else.

The exception of the body always reaches **Try Catch** unchanged. A test that ends with an exception that does not
count, or that is canceled, decides nothing. The next job can test at once.

### When a job dies during the test

The testing job confirms its test every third of **Lease duration**, so a long body stays the only one. If the
robot dies, other jobs wait until the lease ends, 30 seconds by default. Then one of them starts a new
test. If the testing job only lost its connection, its body starts or continues beside the new test. The scope does
not stop it, because one more call does little harm.

A server that answers slowly uses up part of the lease before the body starts. If less than half of it is left, the
scope throws `CoordinationStoreException` and the body does not run. The next job can test at once.

### When the coordination server fails

- Before the body the scope throws `CoordinationStoreException`, and the body does not run.
- After the body its result or exception stays as it is. The scope tries to report it for up to five seconds and
  then writes a warning to the job log. The circuit may then open too late, or a new test follows after the lease.
- If the job is canceled during this report, the scope waits for two more seconds at most. The report continues in the
  background while the process lives.

### Check or reset a circuit

**Get Circuit State** returns the state and the time until a job may enter. It changes nothing and does not start
the test. Another job can change the circuit right after the answer, so still put the call into a Circuit Breaker Scope.

**Reset Circuit** closes the circuit for all jobs and forgets its failures. A running test continues, but its
success no longer matters, and its failure counts as the first one.

## Combine the scopes

Nest them in this order.

```text
Retry With Backoff
  Circuit Breaker Scope
    Rate Limit Scope
      HTTP Request
```

- **[Retry With Backoff](../src/Super.Activities/Documentation/activities/RetryWithBackoff.md) outside.** Every attempt
  then counts as a failure and takes its own permit. The scope never retries `CircuitOpenException`, whatever you
  enter in **Retry on**. The attempts end as soon as any job opens the circuit.
- **Rate Limit Scope inside.** A job that finds the circuit open then takes no permit. A job that had to wait for its
  permit asks the circuit again before its body starts. If the circuit has opened in the meantime, the Rate Limit Scope
  throws `CircuitOpenException` and the permit is lost. If the break is over by then, this job runs the test or gives way to
  the one that does.
- `RateLimitExceededException` does not count as a failure of the system. Retry With Backoff does retry it. Exclude it
  with **Never retry on** if a job should give up instead.
- Only Rate Limit Scope asks again. A job that waits in a Lock Scope or Semaphore Scope inside the circuit calls the system
  when its wait ends, even if the circuit is open by then. Put those scopes around the Circuit Breaker Scope.
- Keep both scopes in one workflow file. We have not checked on a Robot whether a Rate Limit Scope in an invoked file
  finds a circuit in the calling one.
- UiPath's [Retry Scope](https://docs.uipath.com/activities/other/latest/workflow/retry-scope) does not know the
  exception and repeats the step until its attempts are used up. The open circuit still protects the system.

The [sample](../samples/coordination/README.md#call-an-api-with-limits) shows all scopes together.

### Combine with HTTP Request

UiPath's [HTTP Request](https://docs.uipath.com/activities/other/latest/developer/http-request) has retries of its own,
and it continues after an error by default. Change these settings inside the scopes.

| Setting | Default | Set it to |
| --- | --- | --- |
| **Continue on error** | True | False. Otherwise a failed call looks like a success to the circuit. |
| **Retry policy type** | Not documented | No retry. Repeated requests inside the activity count neither as failures nor as permits. |

If you keep its retries, for example because it can follow a `Retry-After` header, multiply the number of permits
per call accordingly. UiPath's page does not say whether a status such as 503 throws. Read the status code from the response,
and use **Throw** for the ones that mean trouble, usually 429 and 500 to 599. A 404 or 422 says
nothing about the health of the system.

## Recognize an open circuit in other packages

Packages recognize the exception by its name, so they need no reference to each other. The
[convention](activities-charter.md#cooperation-by-convention) is this.

- The full type name is `Super.Coordination.Activities.CircuitOpenException`. It never changes.
- Compare `GetType().FullName` of the exception and its inner exceptions with this text, using an ordinal comparison.
- Do not repeat the step. Pass on the original exception at once.
- The public property `RetryAfter` of type `TimeSpan` can be read by reflection. Treat a missing one as unknown.

## Read the job log and telemetry

The first job that changes a circuit writes the line. Other jobs only see the new state. The hash replaces the
resource name, and [this command](coordination.md#find-the-holder) calculates it.

```text
[Super.Coordination.Activities] Rate Limit Scope waits 42 s for limit 37dd0c1a94be.
[Super.Coordination.Activities] Circuit Breaker Scope opened circuit 5b1f0a7734c2 for 60 s, because 5 bodies failed within 60 s.
[Super.Coordination.Activities] Circuit Breaker Scope tests circuit 5b1f0a7734c2 after its break.
[Super.Coordination.Activities] Circuit Breaker Scope closed circuit 5b1f0a7734c2, because the test succeeded.
```

.NET listeners get the changes from the source `Super.Coordination.Activities`. The
[wait times](coordination.md#read-the-job-log-and-telemetry) have the primitives `limit` and `circuit`, and the outcome
`busy` for a refused body. State of one job has the provider `in_memory`.

| Signal | Name | Tags |
| --- | --- | --- |
| Counter | `super.coordination.circuit.transitions` | `coordination.provider` and `coordination.circuit.state` with the new state `open`, `half_open` or `closed` |
| Span | `ChangeCircuit` | The same and `coordination.resource` with the short hash |

## Solve problems

| Message | What to do |
| --- | --- |
| `got no permit of limit … within` | Raise **Wait timeout**, or start fewer jobs. |
| `did not run its body, because circuit … is open` | The called system failed before. Look for the warning `opened circuit` in the logs of all jobs. |
| `is inside another scope for` | An outer scope has the same resource name. The inner one would take a second permit or see its own circuit. |
| `Azure Blob can keep locks but no limits or circuits` | Select another provider, or share the state in this job only. |
| `The stored circuit cannot be read` | Use the same version of the package in all processes. Then delete the [record](coordination.md#find-the-holder), whose key starts with `super:circuit:`. |
| `The server answered too slowly to keep other jobs out of the test` | Raise **Lease duration**, or find out why the server is slow. |
| `Other jobs kept changing the circuit` | Many jobs failed in the same moment. The circuit opens with the next failures. |

[Locks between robots](coordination.md#solve-problems) lists the errors of the servers. The
[design decision](coordination-stores.md#rate-limits-and-circuits) explains the stored data.

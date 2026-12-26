## Placement

Put the call to a system that can fail into **Body**. Set **Resource** to the same name in every workflow that calls it.
A failed call must throw an exception. In UiPath's **HTTP Request** set **Continue on error** to False and
use **Throw** for status codes that mean trouble.

Place **Retry With Backoff** around this scope and **Rate Limit Scope** inside it. Retry With Backoff stops when
the circuit is open. A Rate Limit Scope that had to wait asks the circuit again and throws the same exception if it has
opened. Place **Lock Scope** and **Semaphore Scope** around this scope, because they do not ask again.

## Server

**Shared by** decides who shares the state. With All jobs, SQL Server 2016 or later, PostgreSQL or Redis keeps it.
Azure Blob is a validation error. The two databases need the table from the folder `content/schema` of this
package. With This job the state stays in the memory of the job, and **Connection string** stays empty.

## States

- **Closed.** Every body runs. When **Failure threshold** bodies fail within **Failure window**, in all jobs together,
  the circuit opens.
- **Open.** The scope throws `CircuitOpenException` without running the body, until **Break duration** ends. The property
  `RetryAfter` tells when a new attempt makes sense. Bodies that are already running continue.
- **Half-open.** One job runs its body as a test, and the others still get the exception. Success closes the circuit
  for all jobs. A failure starts a new break.

The testing job confirms its test while the body runs. If its robot dies, another job tests after **Lease duration**.

## Failures

By default these exceptions do not count. All others do.

- Cancellations, except when a `TimeoutException` is among the inner exceptions, as in a timeout of `HttpClient`.
- `UiPath.Core.BusinessRuleException` and `Super.Activities.DataValidationException` with their subclasses.
- Exceptions of this package, such as `RateLimitExceededException`.

**Count on** replaces this rule with your own list of full type names, separated by commas or new lines. **Never count
on** excludes types and overrides everything else. Both include base types, inner exceptions and all causes in an
aggregate.

A test that is canceled or ends with an exception that does not count decides nothing. The next job can test at once.

## Errors of the server

If the server is not reachable before the body, the scope throws `CoordinationStoreException` and the body does not run.
The same happens to a test if the server needs more than half of **Lease duration** to answer.
Afterwards the result of the body stays as it is, and the scope writes a warning to the job log. The body's own exception reaches **Try Catch** unchanged.

A job cannot be suspended inside this scope. Activities such as **Wait for Form Task and Resume** in the body are a
validation error. In the Main workflow of an Orchestration Process, place this scope inside a **No Persist Scope**.

## Minimal XAML

Assign the password output of **Get Credential** to `connection` first. Replace the empty
Sequence in the body with your steps.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="connection" />
  </Sequence.Variables>
  <super:CircuitBreakerScope Provider="Redis" ConnectionString="[connection]" Resource="invoices/api"
      FailureThreshold="5" BreakDuration="0:01:00">
    <super:CircuitBreakerScope.Body>
      <ActivityAction>
        <Sequence DisplayName="Call the API" />
      </ActivityAction>
    </super:CircuitBreakerScope.Body>
  </super:CircuitBreakerScope>
</Sequence>
```

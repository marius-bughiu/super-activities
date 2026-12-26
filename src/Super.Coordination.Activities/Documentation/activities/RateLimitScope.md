## Placement

Put the call to a system with a rate limit into **Body**. Set **Resource** to the same name and **Permits**,
**Interval** and **Burst** to the same values in every workflow that shares the limit. Prepare the data of the
call before the scope.

Place this scope inside **Circuit Breaker Scope** and **Retry With Backoff**, so that every attempt takes a permit and
an open circuit takes none. Keep both scopes in the same workflow file.

## Server

**Shared by** decides who shares the state. With All jobs, SQL Server 2016 or later, PostgreSQL or Redis keeps it.
Azure Blob is a validation error. The two databases need the table from the folder `content/schema` of this
package. With This job the state stays in the memory of the job, and **Connection string** stays empty.

## Permits

The limit works like a bucket. It holds up to **Burst** permits, or as many as **Permits** when that is zero. Each run
of the body takes one. Permits come back one by one, spread evenly over **Interval**. With 10 permits per minute, ten
bodies can start at once after a quiet time, followed by one every six seconds. Set **Burst** to 1 if the system
counts strictly.

The server spaces the start times. A slow answer or a busy robot can start a body later than its time, but never earlier.
Two bodies can then start closer together. Set **Permits** a little lower than the limit of a system that counts strictly.

A permit is used up when the server grants it. It does not come back when the body fails or the job is canceled
while it waits.

## Waiting

The scope asks the server once and gets its own start time, in the order of the requests. It sleeps until then without a
connection and writes a line to the job log. If that time is further away than **Wait timeout**, it throws
`RateLimitExceededException` at once and takes no permit. The property `RetryAfter` tells when the next one is free.

Inside a **Circuit Breaker Scope** it asks the circuit again after the wait. If the circuit has opened in the meantime,
it throws `CircuitOpenException` instead of running the body, and its permit is lost.

If the server is not reachable, the scope throws `CoordinationStoreException` and the body does not run. The body's own exception reaches **Try Catch** unchanged.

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
  <super:RateLimitScope Provider="Redis" ConnectionString="[connection]" Resource="invoices/api"
      Permits="10" Interval="0:01:00">
    <super:RateLimitScope.Body>
      <ActivityAction>
        <Sequence DisplayName="Call the API" />
      </ActivityAction>
    </super:RateLimitScope.Body>
  </super:RateLimitScope>
</Sequence>
```

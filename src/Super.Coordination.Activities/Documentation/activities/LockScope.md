## Placement

Put the steps that use a shared resource into **Body**, for example the update of a ledger file.
Set **Resource** to the same name in every workflow that uses this resource. Leave slow
preparation outside, because other jobs wait until the body ends.

Bind **Connection string** to the password output of **Get Credential**. No Super Initialize or
project settings are required.

## Waiting

A free resource is taken at once. Otherwise the scope writes a line to the job log and asks
again every one to two seconds until **Wait timeout** ends. Then it throws
`LockNotAcquiredException`. Zero makes a single attempt. Waiting jobs enter in no fixed order.

An unreachable server fails the scope at once with `CoordinationStoreException`. A job that is
already waiting continues through a short outage.

## Losing the lock

The scope confirms its lock while the body runs. **Lease duration** sets how long PostgreSQL,
Redis and Azure Blob keep the lock without a confirmation. SQL Server keeps it as long as the connection
exists. If the lock is gone or cannot be confirmed in time, the scope cancels the body and
throws `LeaseLostException`.

Cancellation reaches activities that wait. A step that blocks runs to its end, and synchronous
steps after it can still run. Finished steps are not undone. After a restart or failover of the
server another job can enter before this scope notices the loss. Let the target system reject
a second write that would do harm.

## Ending and suspending

The scope releases the lock when the body succeeds, fails or is canceled. The body's own
exception reaches **Try Catch** unchanged. A failed release is a warning in the job log.

A job cannot be suspended while it holds a lock. Activities such as **Wait for Form Task and
Resume** in the body are a validation error. This was checked against the metadata of UiPath's
packages, but not yet in Studio. In the Main workflow of an Orchestration Process, place this
scope inside a **No Persist Scope**.

A scope inside another one with the same **Resource** and **Provider** fails, because it would
wait for its own job.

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
  <super:LockScope Provider="Redis" ConnectionString="[connection]" Resource="finance/ledger">
    <super:LockScope.Body>
      <ActivityAction>
        <Sequence DisplayName="Update the ledger" />
      </ActivityAction>
    </super:LockScope.Body>
  </super:LockScope>
</Sequence>
```

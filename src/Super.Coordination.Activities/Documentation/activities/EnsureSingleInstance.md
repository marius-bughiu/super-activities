## Placement

Put the whole process into **Body**. An activity cannot end a job successfully from the middle of
a workflow, so steps after this scope run even when the body was skipped. Check **Entered**
before steps that depend on it.

## When another job is running

- **Exit** skips the body, writes one line to the job log and continues after the scope. The
  job ends as Successful when no steps follow. **Entered** is false.
- **Wait** waits for the other job up to **Wait timeout** and then throws
  `LockNotAcquiredException`.
- **Fail** throws `LockNotAcquiredException` at once.

Only **Wait** uses **Wait timeout**.

## Which jobs count

The scope compares the process names that the Robot reports. Jobs in all folders and tenants
count if they use the same server. Set **Instance key** to separate them, or to let different
processes exclude each other. A host that reports no process name needs a key.

If one queue trigger starts all jobs of the process, its limit for pending and running jobs
can be enough. That limit does not count jobs started by people, other triggers or the API.

After a crash the server keeps the place until the connection or the **Lease duration** ends.
With **Exit**, jobs that start in this time are skipped too. A lost lock, release and suspension
work as described for [Lock Scope](LockScope.md).

## Minimal XAML

Assign the password output of **Get Credential** to `connection` first. Replace the empty
Sequence in the body with your process.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="connection" />
  </Sequence.Variables>
  <super:EnsureSingleInstance Provider="Redis" ConnectionString="[connection]" WhenRunning="Exit">
    <super:EnsureSingleInstance.Body>
      <ActivityAction>
        <Sequence DisplayName="Post the invoices" />
      </ActivityAction>
    </super:EnsureSingleInstance.Body>
  </super:EnsureSingleInstance>
</Sequence>
```

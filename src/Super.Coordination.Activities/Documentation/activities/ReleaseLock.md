## Placement

Place this activity in the **Finally** block of the **Try Catch** that contains
[Acquire Lock](AcquireLock.md). Bind **Handle** to the variable of that activity.

**Finally** runs only when no error occurs or a **Catch** handles it. After any other error the
lock is released when the workflow ends or is aborted.

An empty handle is ignored. If Acquire Lock fails, the workflow therefore receives its error and
not a second one from here.

## Check the result

**Was held** is true when the job kept the lock until now. False means that the lock was lost,
already released or never taken. Another job may have entered after a loss, so check the
finished steps.

The activity waits up to two seconds for the server. A failed release is a warning in the job
log and no error. The server frees the lock later, as described for [Lock Scope](LockScope.md).

## Minimal XAML

Use the variable from Acquire Lock instead of declaring a new one.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="super:LockHandle" Name="ledger" />
  </Sequence.Variables>
  <super:ReleaseLock Handle="[ledger]" />
</Sequence>
```

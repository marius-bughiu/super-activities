## Placement

Prefer [Lock Scope](LockScope.md). Use this activity only when the protected steps start and end
in different places of a workflow file, for example in two states of a State Machine. It takes
the same lock as a Lock Scope with that **Resource**.

1. Create a variable of type `Super.Coordination.Activities.LockHandle` and bind it to **Handle**.
2. Place this activity in the **Try** block of a **Try Catch**.
3. Place [Release Lock](ReleaseLock.md) with the same variable in the **Finally** block.

Waiting and the errors work as described for [Lock Scope](LockScope.md).

## Check the lock

Nothing stops the workflow when the lock is lost. Check `IsHeld` on the handle before each
important step. It becomes false when the server gives the lock away or cannot be reached.

The activity cannot block the suspension of the job after it has finished. A job that is
suspended while it holds the lock fails with an error. Run Release Lock first.

## Keep the lock in one workflow

A lock that is still held when the workflow ends or is aborted is released then. If the
workflow is an invoked file, the lock can end with that file. A file invoked with **Isolated**
runs in another process, where the handle does not work. To protect several files, invoke them
in the body of a [Lock Scope](LockScope.md).

## Minimal XAML

Assign the password output of **Get Credential** to `connection` first. Declare `ledger` where
Release Lock can use it too.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="connection" />
    <Variable x:TypeArguments="super:LockHandle" Name="ledger" />
  </Sequence.Variables>
  <super:AcquireLock Provider="Redis" ConnectionString="[connection]"
      Resource="finance/ledger" Handle="[ledger]" />
</Sequence>
```

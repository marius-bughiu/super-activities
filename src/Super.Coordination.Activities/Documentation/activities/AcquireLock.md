## Placement

Prefer [Lock Scope](LockScope.md). Use this activity only when the protected steps start and end
in different places. It takes the same lock as a Lock Scope with that **Resource**.

1. Create a variable of type `Super.Coordination.Activities.LockHandle` and bind it to **Handle**.
2. Place this activity in the **Try** block of a **Try Catch**.
3. Place [Release Lock](ReleaseLock.md) with the same variable in the **Finally** block.

Waiting and the errors work as described for [Lock Scope](LockScope.md).

## Check the lock

Nothing stops the workflow when the lock is lost. Check `IsHeld` on the handle before each
important step. It becomes false when the server gives the lock away or cannot be reached.

The activity cannot block the suspension of the job after it has finished. A job that is
suspended while it holds the lock fails with an error. Run Release Lock first. A lock that is
still held at the end of the workflow is released then.

## Minimal XAML

Bind **Connection string** and **Handle** to variables.

```xml
<super:AcquireLock
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities"
    Provider="Redis" Resource="finance/ledger" />
```

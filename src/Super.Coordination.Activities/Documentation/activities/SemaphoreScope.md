## Placement

Put the steps into **Body** that only a few jobs may run at a time, for example the use of an
application with two licensed seats. Set **Maximum holders** to that number.

Use the same **Resource** and the same **Maximum holders** in every workflow. Each job applies its
own value, so the largest one decides how many jobs can be inside. A semaphore and a
[Lock Scope](LockScope.md) with the same name do not exclude each other.

Waiting, a lost place, release and suspension work as described for [Lock Scope](LockScope.md).
A crashed job keeps its place until the server frees it. The other places stay usable.

## Minimal XAML

Bind **Connection string** and replace the empty Sequence with your steps.

```xml
<super:SemaphoreScope
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities"
    Provider="Redis" Resource="OCR license" MaxHolders="2">
  <super:SemaphoreScope.Body>
    <ActivityAction>
      <Sequence DisplayName="Read the scans" />
    </ActivityAction>
  </super:SemaphoreScope.Body>
</super:SemaphoreScope>
```

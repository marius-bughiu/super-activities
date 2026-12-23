## Placement

Put the steps into **Body** that only a few jobs may run at a time, for example the use of an
application with two licensed seats. Set **Maximum holders** to that number.

Use the same **Resource** and the same **Maximum holders** in every workflow. Each job applies its
own value, so the largest one decides how many jobs can be inside. A semaphore and a
[Lock Scope](LockScope.md) with the same name do not exclude each other.

Waiting, a lost place, release and suspension work as described for [Lock Scope](LockScope.md).
A crashed job keeps its place until the server frees it. The other places stay usable.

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
  <super:SemaphoreScope Provider="Redis" ConnectionString="[connection]" Resource="OCR license" MaxHolders="2">
    <super:SemaphoreScope.Body>
      <ActivityAction>
        <Sequence DisplayName="Read the scans" />
      </ActivityAction>
    </super:SemaphoreScope.Body>
  </super:SemaphoreScope>
</Sequence>
```

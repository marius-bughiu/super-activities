## Placement

Use this activity when a finished step must run again before its **Retention** ends, for example
after a posting was reversed. A maintenance workflow is a good place. In the workflow that does the
work it would remove the protection against a second run.

Use the same **Key**, **Key scope**, **Provider** and server as the activity that recorded the step.

## Results

**Was cleared** is True when a finished step was removed and False when there was none. Its stored outputs
are deleted too. A step that failed needs no clearing, because its key is already free.

The activity throws `StepInProgressException` while a [Run Once](RunOnce.md) scope works on the step. After a
crash of that job wait until its **Lease duration** has ended.

## Minimal XAML

Assign the password output of **Get Credential** to `connection` first.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:sec="clr-namespace:System.Security;assembly=System.Private.CoreLib"
    xmlns:super="clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="sec:SecureString" Name="connection" />
  </Sequence.Variables>
  <super:ClearIdempotencyKey Provider="Redis" ConnectionString="[connection]" Key="INV-4711/post" />
</Sequence>
```

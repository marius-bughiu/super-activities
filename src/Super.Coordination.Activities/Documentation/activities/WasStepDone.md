## Placement

Place this activity before work that is only useful for an unfinished step, for example before you
open an application. Use the same **Key**, **Key scope**, **Provider** and server as the activity
that records the step.

The activity claims nothing. Two jobs can both get False and then do the same work. Use
[Run Once](RunOnce.md) for the side effect itself.

## Results

**Is done** is True after [Run Once](RunOnce.md) or [Mark Step Done](MarkStepDone.md) has finished the
step and until its **Retention** ends. It is False while a job still works on the step.

**Outputs** returns the values that were stored with the step. It is empty when there are none. The
activity throws `StepOutputException` if they cannot be read.

An unreachable server is an error and never the answer False.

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
    <Variable x:TypeArguments="x:Boolean" Name="posted" />
  </Sequence.Variables>
  <super:WasStepDone Provider="Redis" ConnectionString="[connection]" Key="INV-4711/post"
      IsDone="[posted]" />
</Sequence>
```

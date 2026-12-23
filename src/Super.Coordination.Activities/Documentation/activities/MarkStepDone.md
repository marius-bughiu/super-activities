## Placement

Prefer [Run Once](RunOnce.md). Use this activity only when a step starts and ends in different places of
a workflow. Place it directly after the side effect. If the job ends between the two, the step
counts as not done and is repeated.

Check with [Was Step Done](WasStepDone.md) before the work. Between the two activities nothing keeps
another job from doing the same step.

## Results

The activity records the step for **Retention**, 30 days by default. If it was recorded before, that
record and its outputs stay, and **Already done** is True.

It throws `StepInProgressException` while a Run Once scope of another job works on the step.

**Outputs** is optional. The server stores the values as readable text, so leave out personal data.
The [rules of Run Once](RunOnce.md#outputs) apply. A refused value throws `StepOutputException`,
but the step still counts as done.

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
  <super:MarkStepDone Provider="Redis" ConnectionString="[connection]" Key="INV-4711/post" />
</Sequence>
```

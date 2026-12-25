## Placement

Use this activity after somebody has repaired a system, so that jobs do not wait for the end of the break. Use the same
**Resource**, **Shared by**, **Provider** and server as [Circuit Breaker Scope](CircuitBreakerScope.md).

With **Shared by** This job it only reaches the circuit of its own job.

## Effect

The circuit closes for all jobs, and earlier failures no longer count. **Was open** is True when it was open or half-open.
A line in the job log records that.

A test that is running at this moment continues. Its success no longer matters, and its failure counts as the first new
one.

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
    <Variable x:TypeArguments="x:Boolean" Name="wasOpen" />
  </Sequence.Variables>
  <super:ResetCircuit Provider="Redis" ConnectionString="[connection]" Resource="invoices/api"
      WasOpen="[wasOpen]" />
</Sequence>
```

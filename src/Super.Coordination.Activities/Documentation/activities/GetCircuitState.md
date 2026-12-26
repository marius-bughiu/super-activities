## Placement

Use this activity before work that is only useful when a system answers, for example before you open an application or take a
queue item. Use the same **Resource**, **Shared by**, **Provider** and server as [Circuit Breaker Scope](CircuitBreakerScope.md).

The activity changes nothing and does not start the test after a break. Another job can change the circuit right after
the answer. Put the call itself into a Circuit Breaker Scope.

## Results

**State** is `Closed` when every body runs and also when no job has used the circuit yet. It is `Open` until the break
ends and `HalfOpen` afterwards, until a test has succeeded.

**Retry after** is the time until a job may enter. In the half-open state it is zero when a test can start, and otherwise
the time that the present test has left before it counts as abandoned.

An unreachable server is an error and never the answer Closed.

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
    <Variable x:TypeArguments="super:CircuitState" Name="state" />
  </Sequence.Variables>
  <super:GetCircuitState Provider="Redis" ConnectionString="[connection]" Resource="invoices/api"
      State="[state]" />
</Sequence>
```

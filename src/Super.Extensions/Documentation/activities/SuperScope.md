## Placement

Keep [Super Initialize](SuperInitialize.md) first in each XAML entry point
and test case to satisfy **SUPER-001**. Put **Super Scope** after it. Add
each step you want checked directly to **Activities**, in execution order.

An extension that implements `ISuperScopeInterceptor` can allow, deny or
wrap each direct child before it starts. Register it through extension
discovery or, in a custom host, through `UseSuperExtensions`. **Without an
interceptor, the scope runs like a Sequence.** An empty scope does nothing.
Adding a scope does not guarantee that a required policy loaded. Check
[Get Super Status](GetSuperStatus.md) for the expected extension before
starting work that depends on it.

## What the scope checks

If you put a Sequence inside the scope, the Sequence is the direct child.
Its own steps run without individual checks by the enclosing scope. To check
steps inside a branch or loop, put another **Super Scope** there. The outer
scope handles a nested scope as one child. The inner scope checks its own
children in turn.

On each attempt the interceptors run in registration order, before the
child's arguments are evaluated. A denial prevents the child from starting.
Put a **Try Catch** around the scope and catch
`Super.Extensions.SuperPolicyViolationException` to handle the denial.
Its `ChildId` identifies the blocked activity in the workflow definition.
Earlier steps can already have made changes.

A wrapper can time the child through asynchronous work and observe faults
before they propagate. Wrappers finish in reverse order, even when a later
interceptor denies the attempt. The workflow cannot persist while a wrapped
child runs. A wrapper may request an immediate retry after an eligible fault,
up to three attempts in total. Only retry work that is safe to repeat.

## Minimal XAML

Both Write Line activities are direct children.

```xml
<super:SuperScope
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions">
  <WriteLine Text="First step" />
  <WriteLine Text="Second step" />
</super:SuperScope>
```

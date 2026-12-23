## Placement

Run after screening and before the model call. Bind **Wrapped text** to a private
String variable. The result contains an instruction, fresh random boundaries and
a marker on each non-whitespace token. Keep your task separate. The model may
ignore boundaries. Validate the response before using it. An input over 65,536
UTF-16 code units raises `ArgumentOutOfRangeException`.

The activity works on its own. For projects enforcing SUPER-001, put
**Super Initialize** first in the entry point.

## Minimal XAML

```xml
<guard:WrapUntrustedText
    xmlns:guard="clr-namespace:Super.Guardrails.Activities;assembly=Super.Guardrails.Activities"
    Text="Order dispatched." />
```

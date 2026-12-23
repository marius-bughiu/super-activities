## Placement

Run on a plain text reply before using it. Bind **Allowed** to a Boolean variable
and branch on the result. Inspect **Violations** for fixed rule IDs. A false result
does not interrupt the workflow automatically. For a structured reply, add
**Validate JSON Schema** from M.Super.Json.Activities and check its result too.

Configure **Project Settings → Super Guardrails → Output policy** using JSON such as
`{"allowedDomains":["orders.example"],"maxLength":1024}`. A blank policy blocks
recognized links and domains and checks for sensitive values. An unreadable policy
or disabled Super settings reader blocks the reply. Authorize the final destination
separately before opening any link.

The activity works on its own. For projects enforcing SUPER-001, put
**Super Initialize** first in the entry point.

## Minimal XAML

```xml
<guard:CheckOutputPolicy
    xmlns:guard="clr-namespace:Super.Guardrails.Activities;assembly=Super.Guardrails.Activities"
    Text="Order dispatched." />
```

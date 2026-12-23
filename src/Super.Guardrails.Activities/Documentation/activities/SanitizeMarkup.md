## Placement

Run on HTML or Markdown before displaying a plain text preview. Link labels can
remain. Destinations, images and active elements are removed. Check output policy
on the original text so removal does not hide a disallowed link from that check.

Use **Plain text** in a text-only control. The converter does not evaluate CSS or
follow links. Hidden instructions can remain as text. Inputs over 65,536 UTF-16
code units raise `ArgumentOutOfRangeException`. Excessive expansion or conversion
failure raises `FormatException`.

The activity works on its own. For projects enforcing SUPER-001, put
**Super Initialize** first in the entry point.

## Minimal XAML

```xml
<guard:SanitizeMarkup
    xmlns:guard="clr-namespace:Super.Guardrails.Activities;assembly=Super.Guardrails.Activities"
    Text="&lt;p&gt;Order dispatched&lt;/p&gt;" />
```

## Compare two documents

1. Set **Expected** to the document before the change and **Actual** to the one after it. Both accept JSON
   text, a JToken or a dictionary.
2. Bind **Are equal** to a Boolean. Bind **Differences** to a
   `Super.Json.Activities.JsonDifference` array.
3. List values that always change in **Ignored paths**, for example `{"/id", "$..updatedAt"}`
   in Visual Basic. Start a JSON Pointer with `/` and a JSONPath with `$`.

An ignored value counts as missing in its own document. This matters for a filter such as
`$.lines[?(@.draft)]`, which can match a line in one document only. In an array, the other items move up.
A pointer then names the position in **Actual**, or in **Expected** for a removed item.

Each difference has a **Pointer**, a **Kind** (`Added`, `Removed` or `Changed`) and the **Expected** and
**Actual** values. A new object or array is one difference. The values can be
sensitive. `ToString` returns only the kind and the pointer.

Member order, white space and the notation of a number do not matter. `1` and `1.0` are equal. The
number `1` and the text `"1"` differ, and so do null and a missing member.

Arrays are compared by position. Turn on **Ignore array order** to compare all arrays as
collections. Repeated items still count. An item without an equal partner is reported as removed and
added, not as changed.

To check the shape of a document instead of its values, use [Validate JSON Schema](ValidateJsonSchema.md).

## Minimal XAML

The documents are equal.

```xml
<super:CompareJson
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Expected="[CObj(&quot;[1, 2]&quot;)]" Actual="[CObj(&quot;[2, 1.0]&quot;)]" IgnoreArrayOrder="True" />
```

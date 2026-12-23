## Before adding an item

1. Set **Data** to the specific content dictionary, a JObject, a JToken or JSON text.
   A string is a whole JSON document. To check a JSON string value, include its quotes.
2. Supply **Schema** as trusted JSON text. A schema without `$schema` uses draft-07.
   Also supported are draft 4, draft 6, 2019-09 and 2020-12. Use local references.
   Formats are annotations. A malformed schema is a configuration error.
3. Bind **Is valid** and **Errors**. Add the item only when **Is valid** is True.
   An empty errors array means success. Invalid JSON text reports a document error.

Each error has a **Pointer**, **Keyword** and **Message**. A pointer such as
`/lines/1/quantity` addresses the second row. An empty pointer means the root.
A missing field uses the pointer where the field was expected. In field names
`~0` represents `~` and `~1` represents `/`. Treat these names as potentially sensitive.

To skip the output check, set **Throw on invalid** to True. Put validation
and Add Queue Item inside Try Catch. Catch `UiPath.Core.BusinessRuleException`
to handle the complete list. If the UiPath.System.Activities package cannot
supply that exception type, the workflow reports a setup error instead.

## Minimal XAML

The number 42 satisfies this integer schema.

```xml
<super:ValidateJsonSchema
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Data="[CObj(&quot;42&quot;)]" Schema='{}{"type":"integer"}' />
```

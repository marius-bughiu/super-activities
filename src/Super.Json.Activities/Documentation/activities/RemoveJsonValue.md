## Remove one value

1. Set **Document** to JSON text, a JToken or a dictionary.
2. Set **Pointer** to the value, for example `/internalNote` or `/lines/0`. In names, write `~` as `~0`
   and `/` as `~1`.
3. Bind **Result**. The document itself is not changed.

**Removed** is False if the value did not exist. That is not an error. Removing an array item
moves the later items up. To remove several items of an array, start with the last one. The whole document
cannot be removed.

## Minimal XAML

The result is `{"id":1}`.

```xml
<super:RemoveJsonValue
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Document="[CObj(&quot;{&quot;&quot;id&quot;&quot;:1,&quot;&quot;note&quot;&quot;:2}&quot;)]" Pointer="/note" />
```

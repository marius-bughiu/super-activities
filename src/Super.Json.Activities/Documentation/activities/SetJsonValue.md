## Change one value

1. Set **Document** to JSON text, a JToken or a dictionary.
2. Set **Pointer** to the place of the value, for example `/customer/city`.
3. Set **Value** and bind **Result**. The document itself is not changed.

An existing member or array item is replaced. A new member is added. `/lines/-` appends to an array. In
names, write `~` as `~0` and `/` as `~1`. An empty pointer replaces the whole document.

The parent must exist. Turn on **Create parents** to create missing objects. Arrays are
never created or extended with empty items.

## Values

Text becomes a JSON string, so `[1]` as text is stored as `"[1]"`. Turn on **Value is JSON** to store the
array instead. Numbers, Booleans, dates, dictionaries, lists and JTokens keep their JSON form. Nothing becomes null.

To change many values, use [Merge JSON](MergeJson.md) or [Patch JSON](PatchJson.md).

## Minimal XAML

The result is `{"customer":{"city":"Cluj"}}`.

```xml
<super:SetJsonValue
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Document="[CObj(&quot;{}&quot;)]" Pointer="/customer/city" Value="[CObj(&quot;Cluj&quot;)]" CreateParents="True" />
```

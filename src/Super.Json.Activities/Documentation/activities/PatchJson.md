## Apply operations

Set **Patch** to an array of operations as defined by RFC 6902, as JSON text or a JArray. They run in order.

| Operation | Effect |
| --- | --- |
| `{"op":"add","path":"/lines/-","value":5}` | Sets a member or inserts an array item. `-` is the end of the array. |
| `{"op":"replace","path":"/status","value":"Open"}` | Replaces an existing value. |
| `{"op":"remove","path":"/note"}` | Removes an existing value. |
| `{"op":"move","from":"/a","path":"/b"}` | Moves a value. |
| `{"op":"copy","from":"/a","path":"/b"}` | Copies a value. |
| `{"op":"test","path":"/status","value":"Open"}` | Fails unless the value is equal. |

Put `test` first to protect against a document that changed in the meantime. If one operation
fails, the activity raises an `InvalidOperationException` with its number and there is no result. The error leaves
out the values. **Document** is not changed.

A patch can copy and move 1,000,000 values in total and the result can have 64 levels.

## Minimal XAML

The result is `{"a":2}`.

```xml
<super:PatchJson
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Document="[CObj(&quot;{&quot;&quot;a&quot;&quot;:1}&quot;)]">
  <super:PatchJson.Patch>
    <InArgument x:TypeArguments="x:Object" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">["[{""op"":""replace"",""path"":""/a"",""value"":2}]"]</InArgument>
  </super:PatchJson.Patch>
</super:PatchJson>
```

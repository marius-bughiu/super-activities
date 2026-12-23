## Merge changes

Set **Patch** to a document that contains only the changes. The activity follows RFC 7396.

| Document | Patch | Result |
| --- | --- | --- |
| `{"a":1,"b":2}` | `{"b":3,"c":4}` | `{"a":1,"b":3,"c":4}` |
| `{"a":1,"b":2}` | `{"b":null}` | `{"a":1}` |
| `{"a":{"x":1,"y":2}}` | `{"a":{"y":3}}` | `{"a":{"x":1,"y":3}}` |
| `{"a":[1,2]}` | `{"a":[3]}` | `{"a":[3]}` |

Objects are merged at every level. `null` removes a member. So does a String variable
without a value in a JObject. Every other value replaces the old
one, including arrays. Use [Patch JSON](PatchJson.md) to store a null or to change part of an array.

**Document** and **Patch** accept JSON text, a JToken or a dictionary. Neither is changed.

## Minimal XAML

The result is `{"a":1,"b":2}`.

```xml
<super:MergeJson
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Document="[CObj(&quot;{&quot;&quot;a&quot;&quot;:1}&quot;)]" Patch="[CObj(&quot;{&quot;&quot;b&quot;&quot;:2}&quot;)]" />
```

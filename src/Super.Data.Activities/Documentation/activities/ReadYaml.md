## Read a value

Set **File path** or **Text**. **Result** is a JToken, as **Deserialize JSON** returns it. Read a value with
`Result("queue").ToString()` or pass the result to the activities of M.Super.Json.Activities.

Turn on **All documents** for a file that separates several documents with `---`. The result is then an array.

## What a value becomes

`true`, `false`, `null` and numbers in the form of JSON have a type. `True` and `TRUE` mean the same as `true`, and so on.
Everything else is text. This includes words such as `yes` and `no`, dates and codes such as `007`. A number with more digits than .NET can keep stops the activity.
Put it in quotes, or use [Convert YAML to JSON](ConvertYamlToJson.md).

## Files from others

A YAML tag such as `!!python/object` or `!MyType` can create objects in other libraries. This activity rejects
custom tags. It also limits the size to 16 MiB, the depth to 64 levels and the number of values after aliases
are expanded. A key that occurs twice in one mapping is an error.

## Minimal XAML

```xml
<super:ReadYaml Text="queue: Invoices"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

## Write a value

**Value** accepts a JObject or JArray, a dictionary, a list or JSON text. Bind **Text**, or set **File path** to
write the text to a UTF-8 file. A plain text value needs quotes, because a String is read as JSON.

Texts that another YAML parser could read as another type get quotes, for example `"no"`, `"01067"` and
`"2026-12-31"`. Texts with several lines use the block form. Comments and the layout of a file that
you read before are not kept.

An existing file is replaced after the whole text was written.

## Minimal XAML

```xml
<super:WriteYaml Value="[&quot;[1, 2]&quot;]"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

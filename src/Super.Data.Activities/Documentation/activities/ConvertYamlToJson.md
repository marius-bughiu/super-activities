## Convert a text or a file

Set **File path** or **Text**. **JSON** has the same values. Numbers keep every digit, also those that .NET
has no type for. **Indented** adds line breaks. **All documents** returns an array.

The rules for types, custom tags and limits are those of [Read YAML](ReadYaml.md).

## Minimal XAML

```xml
<super:ConvertYamlToJson Text="retries: 3"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

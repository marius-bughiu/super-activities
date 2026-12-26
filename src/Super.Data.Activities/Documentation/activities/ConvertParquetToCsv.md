## Convert a file

Set **Source file** and **Target file**. **Columns** selects columns and their order. The CSV file is UTF-8 without a
byte order mark and has the exact text of each value.

| Value | Text |
| --- | --- |
| Missing | Nothing between the delimiters |
| Empty text | `""` |
| Number | Decimal point, all digits, no thousands separator |
| Date and time | `2026-12-31T14:30:00.5`, with `Z` for UTC |
| Binary | Base64 |
| List, map or group | JSON |

A program that opens the file can still change it. Excel removes leading zeros and long digits when it opens
a CSV file directly. A text that starts with `=`, `+`, `-` or `@` can run as a formula there. The activity does not
change such values. Check files with text from others before people open them in Excel.

## Minimal XAML

```xml
<super:ConvertParquetToCsv SourceFile="orders.parquet" TargetFile="orders.csv"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

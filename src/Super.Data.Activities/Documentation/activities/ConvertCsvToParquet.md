## Convert a file

1. Set **Source file** and **Target file**. They must be different.
2. Set **Delimiter**, **Culture** and **Encoding** as the CSV file needs them. Excel in German writes a
   semicolon and decimal commas, so use `;` and `de-DE`.
3. Name the types in **Column types**. A column without a type stays text.

The activity never guesses a type. Postal codes, account numbers and `1E5` therefore keep their text.

Without a culture, a number has a decimal point and no thousands separator, and a date is written as `2026-12-31`,
optionally with a time such as `2026-12-31T14:30:00`. A type with `utc` needs `Z` or an offset in the text.
With a culture, a date needs a day, a month and a year of four digits, such as `31.12.2026` for `de-DE`. `31.12.26`, `1.5` and
`10:30` are errors in a date column.

Nothing between two delimiters is a missing value. `""` is an empty value in a column of type `string` or `binary` and a
missing value in every other column. Fields in quotes can contain delimiters and line breaks.
Empty lines are skipped, except in a file with one column.

A value that does not fit stops the activity. The error names the line and the column, but not the value. An old target
stays as it was. Rows are written as they are read, so the size of the file does not matter. At most one row
group is in memory, and it also ends after 256 MiB of compressed data.

## Minimal XAML

Copy the sample [orders.csv](https://github.com/marius-bughiu/super-activities/blob/main/samples/data-files/orders.csv)
into the project folder. Keep the default comma delimiter. This example writes four rows and five text columns
to `orders.parquet`. The quoted name `Fabrikam, Inc.` stays in one field.

```xml
<super:ConvertCsvToParquet SourceFile="orders.csv" TargetFile="orders.parquet"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

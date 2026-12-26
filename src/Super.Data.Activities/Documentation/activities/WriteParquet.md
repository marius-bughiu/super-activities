## Write a table

1. Set **File path**. The folder must exist.
2. Bind **Table**.
3. Name the types that the reader of the file expects in **Column types**. For an amount this is usually
   `New Dictionary(Of String, String) From {{"Amount", "decimal(18,2)"}}`.

Without a name, a Decimal column becomes `decimal(38,s)` with the largest number of decimal places in the
table. A DateTime column becomes `timestamp(us)`, or `timestamp(ns)` if a value needs it. A column of type Object, as
Excel activities create it, takes the type of its values if all of them have the same one.

The new file replaces an old one after the last row was written. If a value does not fit or the workflow is
canceled, the old file stays as it was.

## Choose a compression

**Snappy** works with every reader. **Zstandard** makes smaller files and needs a reader from about 2019 or later.
**Row group size** is the number of rows that readers load or skip together. One group is in memory while
the file is written.

## Minimal XAML

```xml
<super:WriteParquet FilePath="orders.parquet" Compression="Zstandard" Table="[New System.Data.DataTable()]"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

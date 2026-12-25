## Read a file

1. Set **File path**.
2. List the names you need in **Columns**. Other columns are not read from the disk.
3. Bind **Table**. Every column has the type of the file, and missing values are `DBNull`.

A file with more rows than **Maximum rows** fails, so that no workflow continues with a part of the data.
A table can have 100,000,000 values (rows times columns) and 1 GiB of text and binary data. The error names the limit.
Use [For Each Data Batch](ForEachDataBatch.md) for large files.

## Values that .NET cannot hold

A Decimal has 28 to 29 digits and a DateTime has steps of 100 nanoseconds. A file can hold more. Such a value
stops the activity. Add the column to **Text columns** to get its exact text instead. A date or timestamp outside the
years 1 to 9999 has no such text, so you get the number in the file.

Lists, maps and groups become JSON text. Read them with **Query JSON** from M.Super.Json.Activities or with
**Deserialize JSON**.

## Minimal XAML

```xml
<super:ReadParquet FilePath="orders.parquet" MaxRows="50000"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

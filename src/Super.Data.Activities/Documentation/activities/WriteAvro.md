## Write a table

1. Set **File path** and **Table**.
2. If the receiver has a schema, set **Schema file** to its avsc file or **Schema** to its text. The schema must be
   a record with a field for each column. Fields without a column get their default. Save an avsc file as UTF-8.
   Bytes that do not match the encoding are an error.
3. Otherwise leave both empty. The activity creates a schema from the table. **Column types** changes single types.

Avro names contain letters, digits and underscores only. Rename a column such as `Order Id` or `Order.Id` first. The same
rule applies to the fields and enum symbols of your own schema.

A value that does not fit the schema stops the activity with the row and the column. An old file stays as it was.

## Nested fields

A field that is a record, an array, a map or a union of several types takes JSON text. This is the form that
[Read Avro](ReadAvro.md) returns. The first type of a union that accepts the value is used.

## Minimal XAML

```xml
<super:WriteAvro FilePath="orders.avro" Table="[New System.Data.DataTable()]"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

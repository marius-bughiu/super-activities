Use these activities to read and write Parquet, Avro and YAML files. DataTables keep their column types,
large files can be processed in batches, and CSV files convert to and from Parquet without loading them.
The package has no native libraries and works in Windows and cross-platform projects without Super Initialize.
Verification on a live Robot and in Studio is pending.

## Choose an activity

- [Read Parquet](activities/ReadParquet.md) loads a file or some of its columns into a DataTable.
- [Write Parquet](activities/WriteParquet.md) writes a DataTable.
- [Get Parquet Schema](activities/GetParquetSchema.md) lists columns, types and the number of rows without reading data.
- [Read Avro](activities/ReadAvro.md) and [Write Avro](activities/WriteAvro.md) do the same for Avro container files.
- [For Each Data Batch](activities/ForEachDataBatch.md) runs activities for each batch of a large Parquet or Avro file.
- [Convert CSV to Parquet](activities/ConvertCsvToParquet.md) and [Convert Parquet to CSV](activities/ConvertParquetToCsv.md)
  work row by row.
- [Read YAML](activities/ReadYaml.md), [Write YAML](activities/WriteYaml.md) and
  [Convert YAML to JSON](activities/ConvertYamlToJson.md) exchange settings and documents with the JSON activities.

## Name a type

Inputs called **Column types** take a dictionary from column names to type names. Column names are case-sensitive.

| Type name | .NET type of the column |
| --- | --- |
| `boolean` | Boolean |
| `int8`, `int16`, `int32`, `int64` | SByte, Int16, Int32, Int64 |
| `uint8`, `uint16`, `uint32`, `uint64` | Byte, UInt16, UInt32, UInt64 |
| `float`, `double` | Single, Double |
| `decimal(18,2)` | Decimal, with the number of digits in total and after the decimal point |
| `string`, `char`, `binary`, `uuid` | String, Char, Byte(), Guid |
| `date`, `time(us)` | DateOnly, TimeOnly |
| `timestamp(us)` | DateTime without a time zone |
| `timestamp_utc(us)` | DateTimeOffset in UTC |
| `datetime_utc(us)` | DateTime in UTC |
| `duration` | TimeSpan |

Times also accept `ms` and `ns`. A value that its type cannot keep exactly stops the activity with the row and
the column. It is never rounded or cut.

The [online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/data-files.md)
has the complete type mapping, the limits for files from others and the security notes.

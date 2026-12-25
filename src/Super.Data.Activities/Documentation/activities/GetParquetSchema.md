## Look at a file

**Columns** has one row for each column of the file.

| Column | Content |
| --- | --- |
| `Name` | Name of the column |
| `Type` | Type name that **Column types** accepts, or `json` for lists, maps and groups |
| `Nullable` | True if values can be missing |
| `NetType` | .NET type that Read Parquet returns |
| `ParquetType` | Stored type in the words of the Parquet format |

**Row count** comes from the file header. The activity reads no data, so it is fast for a file of any size.

## Minimal XAML

```xml
<super:GetParquetSchema FilePath="orders.parquet"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

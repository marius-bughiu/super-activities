## Compare two tables

1. Set **Expected** to the correct table and **Actual** to the table of the process.
2. Set **Key columns** to the columns that identify a row, for example `{"OrderId"}` in Visual Basic. Without them the
   rows are compared by position.
3. List columns that always change in **Ignored columns**.
4. Pass **Are equal** to UiPath's **Verify Expression**.

**Differences** has one row for each difference:

| Column | Content |
| --- | --- |
| Kind | `ChangedCell`, `MissingRow`, `ExtraRow`, `MovedRow`, `MissingColumn` or `ExtraColumn` |
| RowKey | The key of the row, such as `OrderId=2`. `row 1` without key columns. A number in brackets counts rows with the same key. |
| Column | Name of the column. Empty for a row. |
| Expected, Actual | The two values of a changed cell |
| ExpectedRow, ActualRow | Row numbers in the two tables. The first row is 0. |

The rows can contain personal data. The activity does not log them.

Values count, not column types. The Int32 `1` and the Double `1.0` are equal, and so are the Double `0.1` and the Decimal `0.1`.
All digits of a number count. The Double result of `0.1 + 0.2` is `0.30000000000000004` and differs from `0.3`, so set
**Numeric tolerance** for calculated values. It applies to the exact difference, whatever the size of the numbers. The text
`"1"` and the number `1` differ unless **Convert text** is on. It reads all digits of a number, a decimal point and
ISO 8601 dates, whatever the language of the Robot.

A column without a partner of the same name takes one whose name differs only in upper and lower case. A
name that does not exist in **Key columns** or **Ignored columns** is an error. **Duplicate keys** is above zero if the key
columns do not identify each row. Tolerances never apply to key columns.

## Minimal XAML

The tables are empty and equal.

```xml
<super:DiffDataTables
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Testing.Activities;assembly=Super.Testing.Activities"
    Expected="[New System.Data.DataTable()]" Actual="[New System.Data.DataTable()]" />
```

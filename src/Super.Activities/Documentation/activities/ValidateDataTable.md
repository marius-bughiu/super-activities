## Placement

Use this step after a file or query has filled a table, for example with **Read
Range** or **Read CSV**. It checks the columns and every row, collects all problems
and separates the valid rows from the others. No Super Initialize or project settings
are required.

1. Set **Data table** to the table. The step never changes it.
2. Open **Rules** and add a row for each column that the workflow needs. Use the
   [rules of Validate Arguments](ValidateArguments.md#rules), or `optional` if there is
   nothing to check.
3. Leave **Throw on invalid** on to raise one business exception that lists the
   problems. Turn it off to process **Valid rows** and to send **Error rows** to the
   person who can correct them.

## Columns

A column that is in **Rules** but not in the table is reported as `missing`. A column
that is not in **Rules** is reported as `extra`. Turn on **Allow extra columns** to
accept those. If two names differ only in case, the exact one wins.

A missing or extra column can mean that this is the wrong file. In that case no row
counts as valid. **Valid rows** is empty and **Error rows** has every row. **Errors**
has one entry for each of these columns.

The message for an extra column gives its position and not its name. If a file has no
header, the names come from its first data row and can be sensitive. Read the name from
**Field**, or turn on **Include rejected values** to add it to the message.

## Rows

Every row of the input is in **Valid rows** or in **Error rows**, never in both. The
original order stays. **Error rows** has one more column at the end. It is called
`ValidationErrors` and explains the problems of the row. If the table already has a
column with this name, the new one is called `ValidationErrors2`.

Both results are new tables with the same column names and types. They have no primary
keys, computed columns or read-only columns, so later steps can change them. Rows that
were deleted without **AcceptChanges** are left out.

**Row** in an error counts from 1 for the first data row. In an Excel sheet with a
header in row 1, add 1 to find the row in the sheet.

## Unique values

Add `unique` to a column if no value may appear twice. If a key has more than one
column, add `unique` with the same name to each of them. This order can have several
lines, but each line number only once:

| Column | Rules |
| --- | --- |
| `OrderId` | `required; unique line` |
| `Line` | `required; integer 1..; unique line` |

Nothing shows which of the repeated rows is right, so all of them are reported. Text is
compared exactly, including its case. The number 7 in any type and the text `7` are the
same key. A row with a missing part of the key is skipped. Add `required` to report it.

## Problems and exceptions

Each entry of **Errors** has a **Field** with the name of the column, a **Row**, a
**Rule** and a **Message**. **Row** is empty if the whole column is missing or extra.
All outputs are set before the exception is raised, so an enclosing Try Catch can read
them. The exception lists the first 50 problems and **Errors** has all of them.

[Validate Arguments](ValidateArguments.md#exceptions) explains the type of the exception,
what REFramework does with it and how messages keep the rejected values out of logs.
**Error rows** still contains the original values.

REFramework handles business exceptions only while it processes a transaction. Turn
**Throw on invalid** off if you check the table before that. See the
[sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/reframework-validation).

The step cannot be canceled while it runs. In a local test, 100,000 rows with ten columns
took less than two seconds.

## Minimal XAML

Replace the empty table with the variable that holds your data.

```xml
<super:ValidateDataTable
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Activities;assembly=Super.Activities"
    DataTable="[New System.Data.DataTable()]">
  <super:ValidateDataTable.Rules>
    <InArgument x:TypeArguments="x:String" x:Key="OrderId">required; unique</InArgument>
    <InArgument x:TypeArguments="x:String" x:Key="Amount">required; number 0.01..</InArgument>
    <InArgument x:TypeArguments="x:String" x:Key="DueDate">date 2026-01-01..</InArgument>
  </super:ValidateDataTable.Rules>
</super:ValidateDataTable>
```

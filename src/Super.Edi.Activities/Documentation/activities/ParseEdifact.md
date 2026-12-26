## Read a file

Set **File path** or **Text**. The delimiters come from the UNA segment. Without one the standard delimiters apply. **JSON** has the interchanges with their groups and
transactions. A segment is an array with its identifier and its elements. The build activity turns it back into the same file.

**Tables** has two tables without a map. `Elements` has one row for each value, with `SegmentId`, `Element`, `Repetition`,
`Component` and `Value`. `Interchanges` has the delimiters. The tables are created only if you bind the property.

## Use your names

Set **Map** to the text of your [map](../overview.md). Each transaction in **JSON** then has `data` with your names, and **Tables** has one
table for the transaction and one for each loop. `ParentKey` in a loop is the `Key` of the row in the table above it.
A missing value is null.

## Problems in the file

The activity checks the counts and control numbers of all trailers, and the segments against your map. With **Fail on issues**, the first
problem stops the activity with its segment number and element. Without it, **Issues** has one row per problem. After 1,000 rows, it has only the
first problem of each further message.
A file that cannot be divided into segments always stops the activity. Neither messages nor issues contain values of the file.

## Encoding

The default is UTF-8. Many partners use `iso-8859-1`. A byte that does not fit stops the activity instead of changing a character.

## Minimal XAML

```xml
<super:ParseEdifact FilePath="orders.edi"
    xmlns:super="clr-namespace:Super.Edi.Activities;assembly=Super.Edi.Activities" />
```

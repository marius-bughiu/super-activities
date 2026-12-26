## Write complete interchanges

Set **JSON** or **Tables** in the form that the parse activity returns, and leave **Header** empty. Counts and control numbers of the
trailers are corrected. If they are already correct, the result is the same text as before. Transactions with `data` instead of segments need
the **Map**.

## Create a new interchange

1. Set **Header** to the UNB and, if you use them, UNA and UNG segments that your partner expects, for example
   `UNB+UNOC:3+TESTCO:14+NORTHWIND:14+260101:0000+1'`.
   They also decide the delimiters. Date, time and control numbers in them are replaced.
2. Set **Map** to one [map](../overview.md) and **Control number** to a number that you never used for this partner.
3. Set **JSON** to an object with the names of the map, or to an array with one object per transaction. Or set **Tables**. Each row of the
   first table is a transaction. Rows of a loop need `ParentKey`, and rows with loops need `Key`.

A segment is left out if none of its fields has a value, unless it is required or starts a loop. Format dates as text first. Numbers are
written with a decimal point and all their digits.

## What cannot be written

A delimiter inside a value gets a release character. If the header has no release character, such a value is an error with its position. A character that **Encoding** does not have is an error too.
**Output path** writes the file without a byte order mark. If something fails, the previous file stays.

## Minimal XAML

```xml
<super:BuildEdifact ControlNumber="101" OutputPath="answer.edi"
    Header="UNB+UNOC:3+TESTCO:14+NORTHWIND:14+260101:0000+1&apos;"
    Json='{}{"Number":"PO-1"}'
    Map='{}{"transaction":"ORDERS:D:96A:UN","segments":[{"id":"BGM","fields":{"Number":2}}]}'
    xmlns:super="clr-namespace:Super.Edi.Activities;assembly=Super.Edi.Activities" />
```

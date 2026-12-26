## Write complete interchanges

Set **JSON** or **Tables** in the form that the parse activity returns, and leave **Header** empty. Counts and control numbers of the
trailers are corrected. If they are already correct, the result is the same text as before. Transactions with `data` instead of segments need
the **Map**.

## Create a new interchange

1. Set **Header** to the ISA and GS segments that your partner expects, for example
   `ISA*00**00**ZZ*TESTCO*ZZ*NORTHWIND***^*00501**0*T*:~GS*PO*TESTCO*NORTHWIND****X*005010~`.
   They also decide the delimiters. Date, time and control numbers in them are replaced.
2. Set **Map** to one [map](../overview.md) and **Control number** to a number that you never used for this partner.
3. Set **JSON** to an object with the names of the map, or to an array with one object per transaction. Or set **Tables**. Each row of the
   first table is a transaction. Rows of a loop need `ParentKey`, and rows with loops need `Key`.

A segment is left out if none of its fields has a value, unless it is required or starts a loop. Format dates as text first. Numbers are
written with a decimal point and all their digits.

## What cannot be written

X12 has no way to write a delimiter inside a value, so such a value is an error with its position. Choose other delimiters in **Header** or remove the character. The elements of the ISA segment are filled up to their fixed length. A character that **Encoding** does not have is an error too.
**Output path** writes the file without a byte order mark. If something fails, the previous file stays.

## Minimal XAML

```xml
<super:BuildX12 ControlNumber="101" OutputPath="answer.x12"
    Header="ISA*00**00**ZZ*TESTCO*ZZ*NORTHWIND***^*00501**0*T*:~GS*PO*TESTCO*NORTHWIND****X*005010~"
    Json='{}{"Number":"PO-1"}'
    Map='{}{"transaction":"850","segments":[{"id":"BEG","fields":{"Number":3}}]}'
    xmlns:super="clr-namespace:Super.Edi.Activities;assembly=Super.Edi.Activities" />
```

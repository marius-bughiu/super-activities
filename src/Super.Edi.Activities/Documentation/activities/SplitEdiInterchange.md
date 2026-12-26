## Split a file

Set the input and **Output folder**. Each transaction becomes a complete interchange with the header of its source and correct counts.
The format is found from the first segment. The files are called like the input with a number of six digits, such as
`orders-000001.x12`. An existing file stops the activity.

Without an output folder, **Interchanges** has the parts as texts. They can have 67,108,864 characters together.

**Split by** can also keep whole groups or interchanges together. X12 segments between the ISA and the first group become a part
of their own when you split by transaction or group.

## Large files

The activity reads and writes one segment after the other, so a file can be larger than the memory. It stops after 100,000 parts.
If it fails or is canceled, it deletes the files that it wrote.

## Use the parts

All parts of one interchange have the same control number. Use them for your own processing. A receiver can refuse the second
one as a duplicate.

## Minimal XAML

```xml
<super:SplitEdiInterchange FilePath="orders.x12" OutputFolder="parts"
    xmlns:super="clr-namespace:Super.Edi.Activities;assembly=Super.Edi.Activities" />
```

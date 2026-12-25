## Read a container file

Set **File path** to an Avro object container file, usually with the ending `.avro`. It carries its own schema,
which you get in **Schema**. Messages of a broker have no such header and are not supported.

**Columns**, **Text columns** and **Maximum rows** work as in [Read Parquet](ReadParquet.md). An enum becomes
text. Records, arrays, maps and unions of several types become JSON text with binary values in Base64.
A file of single values, such as a list of strings, has one column with the name `value`.

The activity reads with the schema of the file. It does not convert to a newer reader schema. The codecs
deflate, snappy and zstandard are supported, bzip2 and xz are not.

## Minimal XAML

```xml
<super:ReadAvro FilePath="orders.avro"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities" />
```

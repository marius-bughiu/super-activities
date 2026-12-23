## Write records

1. Set **File path**. The folder must exist.
2. Set **Records** to a collection, for example a JArray, an array of JTokens or a list of dictionaries. A string
   in the collection is JSON text. Put a single record into an array.
3. Leave **Append** off to replace the file. Turn it on to add to the end, for example inside
   [Read JSON Lines](ReadJsonLines.md).

Each record is written on one line as UTF-8 without a byte order mark. The records are read one at a time, so a lazy
collection stays lazy. **Record count** is the number of records written by this step.

## If a record fails

The error names the position of the record and leaves out its content. The file keeps its previous
content in both modes, also if the disk is full. To replace a file, the activity first writes a temporary file named
`.super-json-<ID>.tmp` in the same folder. The new file has the default permissions of the folder. A process that
is terminated can leave the temporary file or an incomplete last line behind.

Only one step can append to a file at a time. A second one fails with an `IOException`.
Records can contain sensitive data. Protect the folder and delete files that are no longer needed.

## Minimal XAML

This adds the line `{"id":1}`.

```xml
<super:WriteJsonLines FilePath="orders.jsonl" Append="True"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities"
    Records="[New String() {&quot;{&quot;&quot;id&quot;&quot;:1}&quot;}]" />
```

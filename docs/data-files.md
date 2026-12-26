# Read and write Parquet, Avro and YAML files

`M.Super.Data.Activities` moves tables between UiPath and data platforms without losing types. It has no native
library, needs no Super Initialize and works in Windows and cross-platform projects. Try the
[sample](../samples/data-files/README.md) first. Each activity has a
[reference page](../src/Super.Data.Activities/Documentation/overview.md).

[Runs on a Robot and in Studio](robot-compatibility.md#check-the-data-file-activities) are still open.

## Choose an activity

| You want to | Use |
| --- | --- |
| Load a file into a DataTable | **Read Parquet**, **Read Avro** |
| Write a DataTable | **Write Parquet**, **Write Avro** |
| Process a file that is too large for memory | **For Each Data Batch** |
| Turn a CSV export into a typed file, or back | **Convert CSV to Parquet**, **Convert Parquet to CSV** |
| See columns, types and the number of rows | **Get Parquet Schema** |
| Read or write settings in YAML | **Read YAML**, **Write YAML**, **Convert YAML to JSON** |

Every activity runs outside the workflow thread and stops at a cancellation. A new file is written
under a temporary name in the same folder and then moved into place. After an error or a cancellation the old file is
unchanged and no partial file is left. If the Robot process is killed, a file with a name such as
`.super-data-<id>.tmp` can remain.

## Types

Columns keep their type and `DBNull` in both directions. The type names are those of **Column types**.

| DataTable column | Parquet | Avro | Read back as |
| --- | --- | --- | --- |
| Boolean, Single, Double | `boolean`, `float`, `double` | The same | The same |
| SByte, Int16, Int32, Int64 | `int8` to `int64` | `int` or `long` | The same ¹ |
| Byte, UInt16, UInt32, UInt64 | `uint8` to `uint64` | `int`, `long` or a decimal with 20 digits | The same ¹ |
| Decimal | `decimal(38,s)`, where `s` is the largest number of decimal places | The same | Decimal, with `s` decimal places |
| String | `string` | `string` | String |
| Char | `string` | `string` | Char ¹ |
| Guid | `uuid` | String with the logical type `uuid` | Guid |
| Byte() | `binary` | `bytes` | Byte() |
| DateTime, no time zone | `timestamp(us)` without a zone | `local-timestamp-micros` | DateTime with kind Unspecified |
| DateTime in a column with `DateTimeMode` Utc | `timestamp(us)` in UTC | `timestamp-micros` | DateTime with kind Utc ¹ |
| DateTimeOffset | `timestamp(us)` in UTC | `timestamp-micros` | DateTimeOffset with offset zero |
| DateOnly | `date` | `date` | DateOnly |
| TimeOnly | `time(us)` | `time-micros` | TimeOnly |
| TimeSpan | `int64` with steps of 100 ns | `long` with steps of 100 ns | TimeSpan ¹ |
| Object | The type of its values, if all have the same one | The same | That type |
| JObject and other types | Not supported. Convert the value to JSON text. | JSON text for a schema that you supply | Text |

¹ The file stores the .NET type in the property `super.data.types`. Other programs ignore it and see the type of the
second or third column. A file of another program has no such property, so an `int` stays an Int32.

`AllowDBNull = False` makes a column required in the file, and a file with a required column gives such a DataTable column.

### Values that do not fit

No value is rounded, cut or moved to another time zone without a word. The activity fails and names
the row and the column. It never names the value, because messages reach logs.

| Case | What happens |
| --- | --- |
| Decimal with more places than its type | Error. `2.50` fits into `decimal(18,1)`, because no information is lost. |
| Decimal column that needs more than 38 digits | Error. Round the values or store text. |
| Decimal of a file with more than 28 digits | Error when reading. List the column in **Text columns** for the exact text. |
| Double with a fraction for a whole-number type, or outside its range | Error |
| Time with steps of 100 ns, such as `DateTime.Now` | The column is stored as `timestamp(ns)`. These cover the years 1677 to 2262. A value outside them is an error. |
| Time with single nanoseconds in a file | Error when reading, or exact text with **Text columns** |
| Date or timestamp of a file outside the years 1 to 9999 | Error when reading. With **Text columns** you get the number in the file, because some databases store infinity this way. |
| DateTimeOffset with an offset other than zero | Error. `timestamp_utc(us)` in **Column types** stores the UTC time, `string` keeps the offset as text. |
| DateTime with kind Local | Stored as the clock time without a zone. Convert it with `ToUniversalTime()` first if the moment matters. |
| DateTime values of kind Utc and of others in one Object column | Error. A normal DataTable column drops the kind itself, before the activity sees it. |
| Object column with values of several types | Error. Set the type in **Column types**. |
| Text for a typed column | Converted only if the text is clearly of that type |

The physical form of a decimal follows the
[Parquet types](https://github.com/apache/parquet-format/blob/master/LogicalTypes.md): 4 bytes up to 9 digits, 8 bytes up to 18 digits and
a fixed length above. Name `decimal(18,2)` for amounts, because many databases expect the declared precision.

### Files of other programs

- The old INT96 timestamps of Spark and Impala are read as DateTime without a zone. The format does not say which
  zone the writer used. Steps of 100 ns are exact in all years from 1 to 9999.
- Lists, maps and groups become JSON text. A map with text keys becomes an object, another map a list of
  `key` and `value`. Binary values become Base64. Writing nested Parquet columns is not supported.
- An Avro union of `null` and one type is a column that can be empty. Other unions become JSON text.
- Avro reads with the schema in the file. It cannot map the data to another reader schema. For **Write Avro** you can
  supply the schema of the receiver, and its fields without a column get their defaults. A default that does not fit its type is an error.
- Field names and enum symbols of an Avro schema can only contain letters, digits and underscores and cannot start
  with a digit, as the specification demands. A schema with other names is rejected. The name of a type can have a namespace with dots.
- Parquet files with encryption, LZO, the old Hadoop form of LZ4 or data in other files are rejected. Avro files
  with bzip2 or xz are rejected. The message names the reason.

## Large files

**For Each Data Batch** keeps one batch and the current page and dictionary of each column in memory. The batch ends at
**Batch size**, after 64 MiB of text and binary data or after 100,000,000 values, which are the rows times the columns.
The file is closed while the body runs, and a change of the file stops the scope.

A test reads the same rows from a small and an eight times larger file. It limits the live memory to 48 MiB for both,
checks the number of batches and compares the bytes allocated per row, so it does not depend on the speed of the
machine. We measured this with .NET 10 on an Apple silicon Mac.

| File | Rows | Batches | Live memory | Allocated per row |
| --- | --- | --- | --- | --- |
| 65 MiB | 380,000 | 38 | 14 MiB | 932 bytes |
| 192 MiB | 1,120,000 | 112 | 14 MiB | 932 bytes |

A second test converts a CSV file with two million rows to Parquet and back. The live memory was 5 MiB.
We did not run a 5 GB file. The following command does. It needs about 6 GB of free space in the temporary folder
and deletes its files at the end. Set `SUPER_DATA_FILE` to the full path of a new file to keep the large Parquet file there, for
example for a run on a Robot. The test does not replace an existing file.

```sh
SUPER_DATA_MB=5120 SUPER_DATA_FILE="$HOME/large.parquet" dotnet test tests/Super.Data.Activities.Tests -c Release -f net8.0 \
  --filter FullyQualifiedName~MemoryDoesNotGrowWithTheFile
```

The page of the file decides the lower bound. A program that writes a page of 100 MiB makes the reader load 100 MiB.
Writers such as Apache Arrow and Spark use about 1 MiB by default.

Write activities take a DataTable that is already in memory. To create a large Parquet file, write a CSV file step
by step and use **Convert CSV to Parquet**. It keeps one row group of the target in memory. A row group ends at
**Row group size** or after 256 MiB of compressed data, also if a few rows have that size.

To join or sort files that are too large for a DataTable, use a database. The [DuckDB decision](duckdb.md#what-to-use) compares the options.

### Why a scope and not a collection

UiPath's **For Each** does not close a file after an error in its body. We checked this for
[JSON Lines](json-activities.md#why-a-scope-and-not-a-collection), and the scope follows the same design.

## CSV files

The reader follows [RFC 4180](https://www.rfc-editor.org/rfc/rfc4180). It accepts line breaks and doubled quotes inside quoted fields
and another delimiter. Every record must have the same number of fields. A byte order mark decides about the encoding, otherwise
**Encoding** or UTF-8 does. Bytes that do not match the encoding are an error, not a replacement character.

A type is never guessed. Columns stay text until **Column types** names a type. Without **Culture**,
numbers have a decimal point and dates are ISO 8601. With `de-DE` the text `1.234,50` is a number and `1.5` is an error, although
.NET alone would read it as 15.

A date in the form of the culture needs a day, a month and a year of four digits. With `de-DE` these are `31.12.2024`, `1.5.2024`,
`1. Mai 2024` and `31.12.2024 14:30`. The texts `1.5`, `12.2026`, `10:30` and `31.12.24` are errors, because .NET would take the
missing parts from the current date and guess the century.

Nothing between two delimiters is a missing value. An empty field in quotes (`""`) is an empty value in a column of type
`string` or `binary`. In a column of any other type it is a missing value too and not an error, because many programs put
quotes around every field.

An exported CSV file has the exact text of each value. Spreadsheet programs can treat a text that starts with
`=`, `+`, `-` or `@` as a formula. The converter does not change data to prevent this. See
[CSV injection](https://owasp.org/www-community/attacks/CSV_Injection) before you send files with foreign text to people.

## YAML

**Read YAML** returns a JToken, so its result works with the [JSON activities](json-activities.md) and with
`Newtonsoft.Json.Linq`. **Write YAML** takes a JObject, a dictionary or JSON text.

`true`, `false`, `null` and numbers in the form of JSON have a type. As in YAML 1.2, `True` and `TRUE` mean the same as
`true`, and so on. `~` and an empty value are null. Everything else is text, also `tRuE`, `no`, `007` and dates.
**Write YAML** puts such texts in quotes, because other YAML versions read them differently. A value with a standard tag
must match the tag, so `!!int 1.5` is an error.

The loader never creates a .NET object from a name in the file. Tags such as `!MyType`, `!!python/object` or
`!<tag:example.com,2026:x>` are rejected. [Configuration files](configuration-activities.md) use the same code.

## Files from others

A small file can declare any size. The readers allocate memory only for data that is really there, and stop at these limits.

| Limit | Value |
| --- | --- |
| Parquet footer or Avro header | 64 MiB |
| Columns and nested fields | 10,000 in up to 32 levels |
| Uncompressed Parquet page or Avro block | 128 MiB |
| Pages and dictionaries of all columns at the same time | 1 GiB, and 64 MiB for converted dictionary values |
| One text or binary value | 64 MiB |
| JSON text of one nested value | 67,108,864 characters |
| Items in one nested value | 1,000,000 |
| Rows of Read Parquet and Read Avro | **Maximum rows**, 1,000,000 by default |
| One table | 1 GiB of text and binary data, and 100,000,000 values (rows times columns) |
| YAML input | 16 MiB with 64 levels |
| YAML after aliases and merge keys (`<<`) are resolved | 1,000,000 keys and values, and 67,108,864 characters |

The limits for YAML count all documents of a text together, and a merged key counts each time it is looked up.

A damaged file stops the activity with an error that names the place. The checksums of Parquet pages and of
Snappy blocks in Avro are verified if the file has them. The formats have no signature, so this shows accidents and
not manipulation. Check where a file comes from in another way.

## Messages of a broker

Kafka messages with a Confluent schema registry start with a zero byte and a schema ID instead of a container header.
Read Avro does not accept them, because it has no access to the registry. The [messaging activities](messaging.md) return
their body as bytes and do not decode it either.

## Libraries

The [target framework decision](target-frameworks.md) explains the .NET version, the four libraries and why the package has
its own Parquet and Avro code.

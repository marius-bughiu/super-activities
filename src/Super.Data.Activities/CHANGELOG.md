# M.Super.Data.Activities

## Unreleased

- Add **Read Parquet**, **Write Parquet** and **Get Parquet Schema**. Column types and missing values
  [survive the round trip](https://github.com/marius-bughiu/super-activities/blob/main/docs/data-files.md#types), and a
  value that does not fit is an error.
- Add **Read Avro** and **Write Avro** for container files, with an optional schema of the receiver.
- Add **For Each Data Batch** to process Parquet and Avro files with bounded memory.
- Add **Convert CSV to Parquet** and **Convert Parquet to CSV**, which do not load the file.
- Add **Read YAML**, **Write YAML** and **Convert YAML to JSON**. Custom type tags are rejected.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Data.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

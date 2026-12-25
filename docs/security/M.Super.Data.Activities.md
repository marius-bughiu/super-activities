# M.Super.Data.Activities

Activities that read, write and convert [Parquet, Avro, YAML and CSV files](../data-files.md). The package works without any
other Super package.

## Destinations

None. The package has no network code. A path to a network share reaches the server of that share through the operating system.

## Data

It reads the files that a step names and returns their rows to the workflow. An error names the row and the column but never the
value. It writes nothing to the log itself. If you turn on argument capture in another Super package, start the display name
of a step with `Private:` to [keep its values out](../telemetry-capture.md#where-filtering-takes-place).

## Local files

**Write Parquet**, **Write Avro**, **Write YAML** and the converters write the file that the step names. It is readable by
everyone who can read the folder. A hidden temporary file `.super-data-<id>.tmp` in the same folder is renamed at the end, so a
failed step keeps the previous file. A killed job can leave the temporary file. See [output of a workflow](local-artifacts.md#output-of-a-workflow).

## Secrets

None.

## Permissions

Read access to the input files, and write access to the folder of an output file.

## Cryptography

None. The files are neither encrypted nor signed, and the readers reject encrypted Parquet files.

## When it fails

It fails closed. A damaged file, an unknown type or a value above a limit raises an error.

- Limits on sizes, counts and depth protect the job from [crafted files](../data-files.md).
- YAML cannot create .NET objects. Tags for types are rejected.
- **Convert Parquet to CSV** copies text as it is. A spreadsheet program can run a cell that starts with `=`, `+`, `-` or
  `@` as a formula, so check text from outside before a person opens the file.

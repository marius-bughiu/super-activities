![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Data.Activities

Read and write Parquet, Avro and YAML files in UiPath. DataTables keep their column types and missing values,
large files are processed in batches and CSV files convert to and from Parquet. The package has no native
libraries and works in Windows and cross-platform projects without Super Initialize.

## Convert an export

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency and install this package.
2. Add **Convert CSV to Parquet**. Set the source, the target and the types of the columns that are not text, for
   example `New Dictionary(Of String, String) From {{"Amount", "decimal(18,2)"}}`.
3. Add **For Each Data Batch** and set the Parquet file. Its body gets a DataTable called `batch` with typed columns.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/data-files) has this workflow and an
export to try it with.

| Activity | Purpose |
| --- | --- |
| Read Parquet, Write Parquet | Load a file or some columns into a DataTable, and write one |
| Get Parquet Schema | Lists columns, types and the number of rows without reading data |
| Read Avro, Write Avro | The same for Avro container files, with an optional schema |
| For Each Data Batch | Runs activities for each batch of a large Parquet or Avro file |
| Convert CSV to Parquet, Convert Parquet to CSV | Convert files row by row |
| Read YAML, Write YAML, Convert YAML to JSON | Exchange YAML with JObject and JSON text |

## Know the limits

- A value that does not fit into its type stops the activity. Nothing is rounded or cut. The
  [type table](https://github.com/marius-bughiu/super-activities/blob/main/docs/data-files.md#types) shows each case.
- Nested columns are read as JSON text. Nested Parquet columns cannot be written.
- Encrypted Parquet files, a few rare codecs and Avro messages of a broker are not supported.
- YAML files cannot create .NET objects. Custom type tags are rejected.

Runs on a licensed Robot and in Studio are [still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-data-file-activities).

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Data.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Data.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Data.Activities.dll` against the release workflow and commit.

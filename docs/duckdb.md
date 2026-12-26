# Spike · SQL over local files with DuckDB

**Decided 2026-12-26 for [UTL-05](https://github.com/marius-bughiu/super-activities/issues/152).
Add no activity and no provider for DuckDB.** The measurements are from one Mac. Nothing on this page has been tried
in Studio, on a Robot, on Windows or on Linux.

## Question

[DuckDB](https://duckdb.org/) runs SQL over CSV, Parquet and JSON files inside the process, without a server. That would
join and sort files that are too large for a DataTable. Should `M.Super.Data.Activities` offer it, and in which form?

| Route | Decision | Main reason |
| --- | --- | --- |
| A **Query Files** activity | No | 130 MiB to download, no .NET 6, and a trust model that does not fit files from others |
| A DuckDB provider for UiPath's **Run Query** | No | The same costs, and an ODBC driver for DuckDB exists already |
| No work beyond the [data file activities](data-files.md) | **Yes** | They filter, join with a small table and add up a file of any size in bounded memory |

## Reasons

- **Size.** Each machine that restores the project downloads 130 MiB and keeps 559 MiB. NuGet has one package for all
  platforms, so a Windows Robot also gets the files for Linux and macOS.
- **.NET version.** DuckDB.NET needs .NET 8 since version 1.5.0. Our activity packages
  [target .NET 6](target-frameworks.md). The last version for .NET 6 contains DuckDB 1.4, which has had
  [no support since November 2026](https://duckdb.org/release_calendar).
- **Files from others.** DuckDB [assumes that SQL and files are trusted](https://duckdb.org/security). A damaged file may
  crash the process or use memory without a limit, and the project does not treat that as a vulnerability. Our own readers
  have [limits for such files](data-files.md#files-from-others). A Robot often reads files that somebody else sent.
- **No read-only mode for files.** The settings below can restrict the folders. In an allowed folder a query can still
  overwrite a file.
- **Overlap.** Users who trust their files can use DuckDB today without a Super package. See [What to use](#what-to-use).
- **Demand.** Nobody has asked for it in the issue yet.

The price of this decision is speed and convenience. DuckDB answered the test query about 100 times faster than
**For Each Data Batch**, and joins of two large files need another tool.

## Size and licenses

Measured after a restore of [DuckDB.NET.Data.Full 2.0.1](https://www.nuget.org/packages/DuckDB.NET.Data.Full/2.0.1) for `net8.0`.

| Package | Download | License |
| --- | --- | --- |
| DuckDB.NET.Bindings.Full 2.0.1 | 130.0 MiB | MIT |
| DuckDB.NET.Data.Full 2.0.1 | 0.5 MiB | MIT |
| Apache.Arrow 23.0.0 | 0.6 MiB | Apache-2.0 |
| Apache.Arrow.Scalars 23.0.0 | 0.1 MiB | Apache-2.0 |

| Platform in the package | Native library | Compressed |
| --- | --- | --- |
| `win-x64` | 59.1 MiB | 19.4 MiB |
| `win-arm64` | 54.1 MiB | 18.2 MiB |
| `linux-x64` | 92.1 MiB | 27.2 MiB |
| `linux-arm64` | 95.5 MiB | 25.3 MiB |
| `osx`, both processors | 127.5 MiB | 39.6 MiB |

The native library also contains [other projects](https://github.com/duckdb/duckdb/tree/v2.0.1/third_party), such as
mbed TLS, zstd, RE2 and Thrift. The NuGet package has the license texts of DuckDB and DuckDB.NET only. Before we ship it,
we would have to collect the other texts and check each license.

A test program loaded the assemblies from the NuGet folder without a list of native files, as a workflow host can do. DuckDB.NET
then failed with `DllNotFoundException`. The [Kafka connection](messaging.md#the-native-library) has code for the same problem.

## Memory and time

The test files have 10,000,000 orders with five columns and 200,000 customers. The query joins both, filters by date and
adds up the amounts for five regions. The CSV file has 507 MiB. **Convert CSV to Parquet** made a file of 247 MiB from it in 15 seconds. All
runs were on an Apple M4 with .NET 8 and with the files in the cache of the system. The memory is the largest resident size of the whole process.

| Query | Time | Memory |
| --- | --- | --- |
| DuckDB, orders in CSV, 4 threads | 0.4 s | 283 MiB |
| DuckDB, orders in CSV, 10 threads | 0.3 s | 415 MiB |
| DuckDB, orders in CSV, 4 threads, `memory_limit` 256 MB | 0.3 s | 191 MiB |
| DuckDB, orders in Parquet, 4 threads | 0.1 s | 137 to 144 MiB |
| **For Each Data Batch**, the same Parquet file, one thread, customers in a Dictionary | 9 to 10 s | 178 to 193 MiB |

For the first 1,000,000 orders, **Read Parquet** and a loop over the DataTable took 1.2 seconds and 353 MiB. DuckDB took 0.1 seconds
and 144 MiB. On the Parquet file DuckDB and the activities returned the same counts and sums.

A sort within each customer over all orders is harder. DuckDB used 1,024 MiB without a limit. With `memory_limit` 512 MB it used
649 MiB and wrote the rest to a temporary folder. Without that folder it stopped with an out of memory error. So the limit
is not exact, and data of the query can be left on the disk of the Robot if the process is killed.

DuckDB also guesses the types in a CSV file. It read amounts with two decimal places as `DOUBLE`. Our
[CSV reader](data-files.md#csv-files) never guesses a type.

## Without a network

`duckdb_extensions()` lists these extensions as part of the library: `parquet`, `json`, `icu`, `core_functions` and `autocomplete`. We ran it
on macOS. The files for the other platforms contain the messages of the Parquet and JSON readers too.

With all network access of the process blocked, queries over CSV, Parquet and JSON files worked. Excel and Avro files and `https:` addresses
need an extension that is not included. DuckDB then tries to download it by itself from
`http://extensions.duckdb.org`. It failed after 2 to 4 seconds with `Extension Autoloading Error`. With a network it would store the
file under `.duckdb/extensions` in the profile of the user. DuckDB [checks the signature](https://duckdb.org/docs/2.0/operations_manual/securing_duckdb/securing_extensions)
of an extension each time it loads it.

## Lock down DuckDB

By default a query can read and write every file of the Robot user and download extensions. These
[settings](https://duckdb.org/docs/2.0/operations_manual/securing_duckdb/overview) worked in this order.

```sql
SET autoinstall_known_extensions = false;
SET autoload_known_extensions = false;
SET allow_community_extensions = false;
SET allowed_directories = ['/data/in'];
SET temp_directory = '/data/tmp';
SET enable_external_access = false;
SET lock_configuration = true;
```

| Attempt after that | Result |
| --- | --- |
| Read a CSV file in the allowed folder | Works |
| Read a file elsewhere, also with `..`, a symbolic link in the allowed folder, `read_text`, `glob` or `sniff_csv` | Refused |
| Read an `https:` address, install an extension or load one from a file | Refused |
| Change a setting | Refused |
| Write to another folder with `COPY` or `ATTACH` | Refused |
| Write to the allowed folder with `COPY` or `ATTACH` | **Works, and replaces an existing file** |
| Read or write in the temporary folder | **Works, and replaces an existing file** |

- DuckDB adds its `temp_directory` to the allowed folders. Without that setting it is `.tmp` in the working directory for a
  database in memory, and a query could read and write there. Use an empty folder for this query only, and set it before
  `enable_external_access`, because DuckDB refuses the change later. With an empty string no folder is added, but a
  sort that does not fit into `memory_limit` fails.
- `access_mode=READ_ONLY` protects only the tables of a DuckDB database. `COPY` still wrote files, and a database in memory
  cannot be opened in this mode.
- DuckDB.NET did not accept `allowed_directories` in the connection string in the two forms that we tried. A provider for
  **Run Query** would depend on the workflow to run the statements above first.
- The path checks had errors before, such as [GHSA-w2gf-jxc9-pf2q](https://github.com/duckdb/duckdb/security/advisories/GHSA-w2gf-jxc9-pf2q)
  and a path traversal that [2.0.1 fixed](https://duckdb.org/2026/11/20/announcing-duckdb-201). DuckDB recommends a sandbox
  of the operating system for SQL that is not trusted.

## What UiPath and Super have already

- **Connect to Database** accepts [five providers](https://docs.uipath.com/activities/other/latest/developer/database-connect),
  among them `System.Data.Odbc` and `Microsoft.Data.Sqlite`. DuckDB publishes an ODBC driver for
  [Windows](https://duckdb.org/docs/2.0/clients/odbc/windows) and [Linux](https://duckdb.org/docs/2.0/clients/odbc/linux), so **Run Query** can
  reach DuckDB without new code. An administrator installs the driver on each Windows machine.
- A provider of our own would only save that installation. It would use
  [IDatabaseProvider](https://github.com/UiPath/Community.Activities/blob/develop/Activities/Database/UiPath.Database/Extensibility/IDatabaseProvider.cs), for
  which we found no guide from UiPath. Such providers [fail on machines in FIPS mode](https://docs.uipath.com/activities/other/latest/developer/release-notes-database-activities). The spike for
  [PostgreSQL, MySQL and Snowflake](https://github.com/marius-bughiu/super-activities/issues/151) has to show first that it works on a Robot.
- **For Each Data Batch**, **Convert CSV to Parquet** and **Convert Parquet to CSV** work with files of any size, run on .NET 6 and need no native library.

## What to use

| You want to | Use |
| --- | --- |
| Filter or add up a large file, also with values from a small table | **Convert CSV to Parquet** if needed, then [For Each Data Batch](data-files.md#large-files) with a Dictionary for the small table |
| Join or sort data that is small enough to load once | Tables in a SQLite file, through **Connect to Database** and **Run Query** |
| Join or sort large files that you trust | The ODBC driver of DuckDB with **Run Query**, or DuckDB on another machine. Use the settings above. |
| Join data that is in a database already | The database |

We have not run the SQLite and ODBC routes for this page. A direct reference to DuckDB.NET in a project can fail because of the
native library, as described [above](#size-and-licenses).

## When to look again

Look again if several users need joins of large files on Robots where nobody can install a driver. These points come first.

1. The package offers one download per platform, or the users accept the size.
2. It is a package of its own for `net8.0`, so `M.Super.Data.Activities` stays without a native library.
3. An activity, not a provider, so the workflow cannot skip the settings above. It accepts one `SELECT`
   with parameters, limits memory, threads and temporary files, and tests that `COPY` and `ATTACH` are refused.
4. The Robot loads the native library from the package folder on Windows and Linux.

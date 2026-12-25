# Target frameworks and libraries of activity packages

This page decides which .NET version an activity package targets and which libraries it may bring. It
was written for the [data file activities](data-files.md) and applies to later packages that need a
large library. The versions were checked on 24 December 2026.

## Decision

- Activity packages target `net6.0` and nothing else.
- If the maintained version of a library needs .NET 8, look for another library or write the small part that is
  needed. Compare the result with a second implementation in the tests.
- If neither is possible, make a separate package for that feature with the single target `net8.0` and say
  in its README that projects need **Minimum Robot version** 24.10 or later.
- Do not add `net8.0` next to `net6.0` to use a newer library on newer Robots only. The two builds
  would have different bugs and read different files, and the tests of one say nothing about the other.
- Shipped libraries are managed code. A native library has a file for each operating system and processor and loads outside the
  control of .NET. Use one only in tests or in a package of its own, as the [Kafka connection](kafka-client.md) does.

## What a project runs on

The Minimum Robot version of a project selects its .NET version. A package has to support the .NET
version of the project, not that of the Robot.

| Minimum Robot version | Project target | A `net6.0` package | A `net8.0` package |
| --- | --- | --- | --- |
| 22.4 | .NET 6 | Works | Restore fails with [NU1202](https://learn.microsoft.com/en-us/nuget/reference/errors-and-warnings/nu1202) |
| 24.10 | .NET 8 | Works | Works |
| 26.10 | .NET 10 | Works | Works |

The versions come from UiPath's page about
[automation projects](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-automation-projects) for Studio 2026.10. A project
keeps its version until somebody changes it, also in a newer Studio. A Robot that is older than the Minimum
Robot version cannot run the project. .NET 6 projects therefore remain after the last .NET 6 Robot is gone.

- Studio [2024.10](https://docs.uipath.com/studio/standalone/2024.10/release-notes/2024-10-1) moved new projects to .NET 8. They need
  Robot 2024.10 or later.
- UiPath's [list of old versions](https://docs.uipath.com/overview/other/latest/overview/out-of-support-versions) ends the extended
  support of Robot 2023.10 on 25 October 2026. The [lifecycle page](https://docs.uipath.com/overview/other/latest/overview/product-lifecycle)
  keeps 2024.10 in extended support until 21 October 2027 and 2025.10 until 30 October 2028.
- That Robot 2023.10 runs on .NET 6 is our reading. We found no UiPath document that says it for this version.

Reconsider the decision when Studio no longer opens projects with Minimum Robot version 22.4, or when a
security fix of a dependency needs a newer target. Dropping `net6.0` is a [breaking change](versioning.md).

## Libraries for data files

| Library | Version | Targets | Result |
| --- | --- | --- | --- |
| [Parquet.Net](https://www.nuget.org/packages/Parquet.Net/5.0.2) | 5.0.2 | Last one with `net6.0` | Not used. It needs [IronCompress](https://www.nuget.org/packages/IronCompress), which is native. |
| [Parquet.Net](https://www.nuget.org/packages/Parquet.Net/5.5.0) | 5.5.0, February 2026 | Last one with `netstandard2.0` and `netstandard2.1`, managed | Not used, see below |
| [Parquet.Net](https://www.nuget.org/packages/Parquet.Net/6.1.0) | 6.1.0, August 2026 | `net8.0`, `net10.0` | Not used, see below |
| [ParquetSharp](https://www.nuget.org/packages/ParquetSharp/26.0.0) | 26.0.0 | Native Apache Arrow library | Tests only |
| [Apache.Avro](https://www.nuget.org/packages/Apache.Avro/1.12.2) | 1.12.2 | `netstandard2.0`, `netstandard2.1` | Tests only |
| [Snappier](https://www.nuget.org/packages/Snappier/1.3.3) | 1.3.3, BSD-3-Clause | `netstandard2.0`, managed. Brings System.Memory and System.Runtime.CompilerServices.Unsafe under the MIT license. | Used |
| [ZstdSharp.Port](https://www.nuget.org/packages/ZstdSharp.Port/0.9.1) | 0.9.1, MIT | `net6.0`, managed, no dependencies | Used |
| [YamlDotNet](https://www.nuget.org/packages/YamlDotNet/18.1.2) | 18.1.2, MIT | `netstandard2.1`, managed, no dependencies | Used |
| [Newtonsoft.Json](https://www.nuget.org/packages/Newtonsoft.Json/13.0.3) | 13.0.3, MIT | Managed | Used, same version as [the JSON package](json-activities.md#jsonnet-version) |

NuGet listed no advisory for these versions. Snappier up to 1.3.0 has the high advisory
[GHSA-pggp-6c3x-2xmx](https://github.com/advisories/GHSA-pggp-6c3x-2xmx), and Parquet.Net 5.5.0 asks for exactly that minimum. YamlDotNet
before 18.1.2 has [GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h).

### Why the package reads Parquet itself

Parquet.Net 5.5.0 would run on .NET 6, but it is no longer the maintained line. We tried it on these points.

- A file with the run-length encoding for booleans, written by Apache Arrow, ended with a `DivideByZeroException`.
- A damaged file of about 20 bytes that declares two billion columns ended with an `OutOfMemoryException`. Version 6.1.0
  did the same. An unattended Robot should not lose its process to one bad file.
- Both versions load the whole chunk of a column. A file with one large row group is then in memory completely, so
  the batches of a scope would not bound it.

The part that the activities need is short: a Thrift reader, five value encodings and the page formats of
the [specification](https://github.com/apache/parquet-format). The tests read files of Apache Arrow C++ and let Arrow read
files of the package.

### Why the package reads Avro itself

An Avro container is a header with a schema and blocks of values, as the [specification](https://avro.apache.org/docs/1.12.0/specification/)
describes in a few pages. Apache.Avro 1.12.2 needs Newtonsoft.Json 13.0.4, above the floor of the JSON package, and
System.CodeDom 10, which it uses to generate classes that no activity needs. Its generic records would also have
to be converted value by value. The tests exchange files with it in both directions.

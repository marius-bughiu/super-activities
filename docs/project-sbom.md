# Inventory a UiPath automation

Use `super sbom` to answer two questions before approving a process for deployment.
Which packages would this project restore, and which DLLs are inside those archives?
Scan the built process package as well to include the compiler's own assemblies.

Install the [Super CLI](cli.md#try-one-project) and the .NET 10 SDK. Studio and a
Robot license are unnecessary. Use a fresh output filename for each report, or
omit `--output` to write UTF-8 JSON to stdout.

```sh
super sbom ./Orders --configfile ./nuget.config --output orders.cdx.json
super sbom ./Orders/project.json --configfile ./nuget.config --format cyclonedx-1.7
super sbom ./Orders.1.0.0.nupkg --offline ./feed --format spdx-2.3 --output orders.spdx.json
```

The default is [CycloneDX 1.6](https://cyclonedx.org/docs/1.6/json/). Choose
[1.7](https://cyclonedx.org/docs/1.7/json/) when the receiving system accepts it.
For [SPDX 2.3](https://spdx.github.io/spdx-spec/v2.3/) use `--format spdx-2.3`.
The [GitHub Action and Azure Pipelines task](../.github/actions/super-sbom)
call the same installed command. They require a new output file. They do not
publish a report or submit a dependency graph.

## Repeat a restore offline

On a connected machine use a **new, private** directory for `--cache`. This preserves
the packages NuGet downloaded. Move that directory to the disconnected machine and
use it as the **feed**. A fixed UTC timestamp lets you compare the reports byte for byte.

```sh
super sbom ./Orders --configfile ./nuget.config --cache ./order-feed \
  --timestamp 2026-03-04T05:06:07Z --output connected.json
super sbom ./Orders --offline ./order-feed \
  --timestamp 2026-03-04T05:06:07Z --output disconnected.json
```

Keep the tool and SDK versions, target framework, runtime identifier, signature
options and actual archive bytes the same. Repacking the project can change assembly
names and bytes. A new version satisfying a range can also change the report.
The output contains no cache directories, feed locations or current paths.
Package and project names, versions, license declarations and DLL paths are part of
the inventory. Treat the results and the cached packages as internal artifacts.

| Option | Effect |
| --- | --- |
| `--configfile` | Pass an explicit, trusted [NuGet configuration](https://learn.microsoft.com/nuget/reference/nuget-config-file) to the SDK. Include the same sources and mappings as the project. Without this option, the NuGet settings of the current user and the machine apply, and a `nuget.config` in the root of the system drive if there is one. The SDK does not search the project directory or the temporary folder. |
| `--offline` | Supply a local, flat or hierarchical NuGet feed. The generated config clears other feeds. The SDK uses offline certificate revocation checks. Do not combine with `--configfile`. |
| `--cache` | Select a package cache. A temporary cache is removed by default. Offline restore requires an empty destination or a new path. For a fresh online resolution, start with an empty cache as well. |
| `--rid` | Select the [runtime identifier](https://learn.microsoft.com/dotnet/core/rid-catalog), such as `win-x64` or `linux-x64`. Portable projects default to the current runtime. Windows and Legacy use a Windows RID and default to `win-x64` when scanning from another OS. |
| `--timestamp` | Set report creation time in UTC with whole seconds, for example `2026-03-04T05:06:07Z`. Otherwise use the current time. |
| `--verify-signatures` | Ask the SDK to verify each signed archive. This may require a local trust store and takes extra time. An unsigned package remains visible as unsigned. |

Configure credentials through an approved [NuGet credential provider or environment
variable](https://learn.microsoft.com/nuget/consume-packages/consuming-packages-authenticated-feeds)
such as `NuGetPackageSourceCredentials_Orders` for a feed named `Orders`.
Use a read-only identity and a trusted config. Do not put credentials in the
command line, URLs or project files. Restore runs noninteractively, and the CLI
discards SDK output to avoid copying secrets from errors. Protect the cache.
[NuGet can reuse an existing package](https://learn.microsoft.com/nuget/consume-packages/managing-the-global-packages-and-cache-folders)
before consulting a feed. Give untrusted jobs neither credentials nor a shared cache.

## Read the inventory

- A source project is an application with a name and optional version.
  A built UiPath process has its own NuGet identity and digest. Supply a package
  containing `content/project.json` or `project.json`. A standalone activity
  library with no workflow manifest is outside this command's scope.
- Package components include the exact resolved ID and version, a NuGet package
  URL (purl), SHA-256 of the entire archive and dependency links. The CLI carries
  forward declared license expressions or the in-package license filename.
  Legacy license URLs are omitted. Missing metadata means the license needs review.
- Each DLL in every selected package is listed, including files under other target
  frameworks, tools, resources and native assets. The CLI reads managed assembly
  names and versions from PE metadata without loading code. Files without a
  managed identity use their filename. A different package or path is a separate
  file even when the bytes match. CycloneDX links files with `super:package` and
  `super:path`. SPDX links packages and files with `CONTAINS`, records assembly
  metadata in comments and includes both SHA-1 and SHA-256 file checksums.
  SPDX requires [the SHA-1](security/cryptography.md#sha-1-in-spdx-reports). CycloneDX reports never compute one.
- In SPDX, packages with DLLs also include a
  [verification code](https://github.com/spdx/spdx-spec/blob/v2.3/chapters/package-information.md#7.9).
  It covers all uncompressed files, including the manifest and any signature.
  The CLI skips directory entries and lists excluded SPDX documents identified by
  `.spdx`, `.spdx.json`, `.spdx.xml`, `.spdx.rdf`, `.spdx.yaml` or `.spdx.yml`.
  This costs an extra read of non-DLL contents. Source projects and packages
  without DLLs have `filesAnalyzed: false` and omit the code.
- `super:signature` is a property in CycloneDX and part of the SPDX package comment.
  `unsigned` means no signature entry was present, `signed-unverified` records its
  presence and `not-applicable` marks a source project. With verification enabled,
  `verified` means [dotnet nuget verify --all](https://learn.microsoft.com/dotnet/core/tools/dotnet-nuget-verify)
  succeeded in this environment. `verification-failed` can also mean missing trust
  roots or a platform limitation. This is separate from the
  [Robot's signature policy](https://docs.uipath.com/robot/standalone/latest/admin-guide/package-signature-verification).

Exit code 0 means the inventory was written. Code 1 keeps the report and flags a
failed signature check. Code 2 means invalid options, input, restore, cancellation
or output failure. The command refuses to overwrite an existing report.

## What can differ from Studio

For source projects the CLI reads direct references from `project.json`. For a
built process, the [nuspec dependency declaration](https://learn.microsoft.com/nuget/reference/nuspec#dependencies-element)
supersedes the embedded project's references. This includes changed versions,
new references and explicitly empty lists. The CLI uses a flat list or selects
the exact framework group, then a group for the same .NET version without
the Windows qualifier, then the unqualified fallback. It does not guess another
.NET version for the process. Only archives without a dependency section fall
back to the embedded project's references. Compare both reports if your
publication step rewrites dependencies.

The CLI restores these references in a temporary SDK project. It does not import the scanned project's build files,
evaluate expressions, execute the workflow or load the inventoried DLLs. It uses
the [NuGet dependency resolver](https://learn.microsoft.com/nuget/concepts/dependency-resolution).
A [Strict reference](https://docs.uipath.com/studio/standalone/latest/user-guide/managing-dependencies)
such as `[2.1.0]` requires exactly that version. A Lowest reference such as `2.1.0`
allows the next compatible version when 2.1.0 is absent. Declared ranges and
transitive requirements are passed to NuGet. Missing packages or incompatible
constraints can fail the restore.

The command recognizes Portable and Windows projects targeting .NET 6, 8 and 10
and maps Legacy to .NET Framework 4.6.1. It recognizes equivalent short and
long NuGet names such as `net461` and `.NETFramework4.6.1`. A process DLL in
`lib/net8.0-windows7.0/` selects the matching Windows group even when the
package also has a Windows 10 group. As in the
[.NET SDK](https://learn.microsoft.com/dotnet/standard/frameworks#os-version-in-tfms),
`-windows` implies `-windows7.0` for the supported targets, and
`-windows10.0.19041` matches `-windows10.0.19041.0`.
The CLI checks `lib` frameworks and dependency
groups when the process manifest omits `dotNetVersion`. The fallback is
.NET 8, as observed in the process archives produced by UiPath CLI 1.208.0.
Ambiguous targets are rejected. The checks cover modern projects. Reconcile
older projects and custom Robot images with the deployment environment.

Studio, Robot and this SDK may use different feed credentials, caches, framework
or RID defaults, runtime policies and prerelease behavior. A Marketplace-only
or tenant-only package needs a configured, accessible source. Studio's implicit
feeds and sign-in state are not copied. The inventory includes more assets than
a Robot necessarily loads. It cannot discover packages downloaded dynamically by
the workflow. Each manifest is limited to 32 MiB and each DLL to 512 MiB.

[CI](../tools/sbom/check.py) compares the package set to real
[UiPath CLI restore](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-rpa-restore)
results, independently hashes every DLL, checks offline reproducibility and runs
[official schema validation](../tools/sbom/ValidateSbom.cs) with digest-pinned
schemas and intentionally invalid reports. The validator uses the
[shared Corvus engine](json-schema-engine.md) with local references for these
multi-document schemas.

If a schema download from `raw.githubusercontent.com` fails, the CI checker
requests the same file at the same tag from the GitHub Contents API without
credentials. Each endpoint gets up to 45 seconds per file. A digest mismatch
or an invalid report still fails the check. Pass `--schemas DIRECTORY` to
`tools/sbom/check.py` to use local schema files instead. Run the fetch tests
offline with `python3 -B -m unittest discover tools/sbom`.

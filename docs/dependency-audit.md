# Audit dependencies

`super deps audit` checks the packages of a UiPath project, a process package or a feed against a policy.
It covers known vulnerabilities, licenses, signatures, prerelease and floating versions, feeds and
suspicious package IDs. It also lists assemblies that call native code, start processes or load
other assemblies.

> **A report without findings is weak evidence for UiPath packages.** Public databases hold few
> advisories for them. On 2026-12-24 neither the NuGet data of OSV nor that of nuget.org named a single UiPath package.
> Follow the release notes and security bulletins of UiPath as well.

The command is part of the unreleased [Super CLI](cli.md). It needs the .NET 10 SDK, because NuGet
resolves the packages. It works like [`super sbom`](project-sbom.md): it restores a generated list of
packages in a temporary folder. It never runs the workflow and never loads one of its assemblies.

## Run it

```sh
super deps audit ./Orders --configfile ./nuget.config --policy ./deps-policy.json
super deps audit ./Orders.1.0.0.nupkg --configfile ./nuget.config --json audit.json
super deps audit --feed ./published-packages --configfile ./nuget.config
```

Always pass the NuGet configuration that the Robot uses. Without `--configfile`, the command
uses the NuGet settings of the current user and the machine. It ignores a `nuget.config` in the project and in the temporary folder.

The table goes to standard output. `--json` and `--sarif` write new files and never replace one.

| Exit code | Meaning |
| --- | --- |
| 0 | Every check ran and nothing reached `failOn`. |
| 1 | At least one finding reached `failOn`. This wins over 3. |
| 2 | The audit could not run. The input, the policy, the configuration or the restore failed, or it was cancelled. |
| 3 | The audit is incomplete and has no finding that fails it. |

An audit is incomplete if a source of advisories or a feed does not answer, the details of an advisory or a package
cannot be read, a snapshot is too old, or nothing records where a package came from. These cases are under
**Not checked** in the report. They never count as clean.

A package ID without any advisory in any source is also **not checked**. That is true for most
UiPath packages, so by default it does not change the exit code. Set `advisories.withoutData` to
`incomplete` if your process needs a person to look at each of these packages.

## Policy

A policy file contains only what you want to change. This one permits three licenses and two feeds,
and records one reviewed advisory.

```json
{
  "$schema": "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/dependency-policy.schema.json",
  "licenses": { "allow": ["MIT", "Apache-2.0", "BSD-3-Clause"] },
  "feeds": { "approved": ["https://api.nuget.org/v3/index.json", "https://pkgs.uipath.com/official/index.json"] },
  "accepted": [
    {
      "rule": "GHSA-8g4q-xg66-9fp4",
      "package": "System.Text.Json",
      "reason": "The process only reads its own files. Update planned.",
      "until": "2027-03-31"
    }
  ]
}
```

`super deps policy` prints the defaults. The [JSON schema](dependency-policy.schema.json) describes
every setting. An unknown name or a wrong value stops the audit with exit code 2. A severity is
`critical`, `high`, `medium`, `low`, `info` or `off`.

| Setting | Default | Why |
| --- | --- | --- |
| `failOn` | `high` | A lower limit would stop most projects on the first day, and the report shows the rest anyway. |
| `advisories.osv` | `true` | On 2026-12-24 OSV listed 786 malicious NuGet packages, and nuget.org listed none of them. |
| `advisories.nuget` | nuget.org | It is a second source, and it learns no package ID from the request. |
| `advisories.privateIds` | empty | Only you know which IDs should stay inside your company. |
| `advisories.unknownSeverity` | `high` | An advisory that nobody has rated can still be serious. |
| `advisories.withoutData` | `report` | Most IDs have no advisory, so a different exit code would soon be ignored. |
| `advisories.maxSnapshotAgeDays` | `30` | New advisories appear daily, and a monthly transfer is realistic for a closed network. |
| `licenses.allow`, `licenses.deny` | empty | Which licenses are acceptable is a decision of your company. |
| `licenses.denied` | `high` | A list that you wrote yourself should be able to stop a release. |
| `licenses.missing` | `info` | Many UiPath and older Microsoft packages have a license file or link instead of an SPDX expression. |
| `signatures.mode` | `configuration` | The audit should expect the same as your NuGet configuration. |
| `signatures.invalid` | `critical` | A changed or damaged package is never acceptable. |
| `signatures.untrusted` | `high` | It only applies when signatures are required, and NuGet would refuse the package then. |
| `versions.prerelease`, `versions.floating` | `medium` | Both are common during development, so they are visible but do not fail the audit. |
| `feeds.approved` | empty | There is no list of feeds that fits every company, so the check is off until you name yours. |
| `feeds.unapproved` | `high` | A package from an unknown feed avoided your review. |
| `confusion.publicFeeds` | nuget.org, UiPath Official | These are the public feeds that Studio projects use. |
| `confusion.exists` | `high` | A stranger, or another product, can supply the next version of your package. |
| `confusion.available` | `low` | Nobody has taken the ID yet, but anyone could. |
| `confusion.reservedIds` | `UiPath.*` | On nuget.org, UiPath has [reserved this prefix](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation). |
| `typosquats.similar` | `high` | The comparison is narrow, so a match deserves a look. |
| `typosquats.knownIds` | empty | IDs of UiPath and Super packages are built in. Add your own. |
| `agentDocs` | [Table](agent-docs.md#what-each-finding-means) | Only [`super deps agent-docs`](agent-docs.md) uses it. |
| `accepted` | empty | Every exception needs a reason, and it should have an end date. |

`feeds` and `confusion.publicFeeds` match the address of a feed. IDs and rules in `accepted` can use
`*` and `?`, but not `*` alone. Entries with `file` and `sha256` only apply to [`super deps agent-docs`](agent-docs.md#policy). An accepted finding stays in the table and in the JSON report.

An entry that could never match also stops the audit. Examples are an empty text, an ID with a blank and a misspelled license in
`licenses.deny`. That list takes identifiers from the [SPDX license list](https://spdx.org/licenses/) and names of your own that start
with `LicenseRef-`. To refuse every other name, use `licenses.allow`.

## What each check means

### Vulnerabilities

A finding has the ID of the advisory, for example `GHSA-8g4q-xg66-9fp4`, and lists its CVE.
The audit asks [OSV](https://google.github.io/osv.dev/api/) for each ID and version, and downloads the
[vulnerability data](https://learn.microsoft.com/en-us/nuget/api/vulnerability-info) of nuget.org.
Both mainly use the GitHub Advisory Database. If they disagree, the higher severity counts.

OSV receives the IDs and versions of all dependencies. It does not receive the name of the audited process.
In a feed scan, it also does not receive the ID of an archive that has a `project.json`, unless a process in the feed depends on it.
List internal IDs in `advisories.privateIds`, or turn OSV off. IDs that OSV did not receive are under **Not checked**. The other
source still covers them.

If OSV names an advisory but does not give its details, the finding stays and the audit is incomplete. IDs that start with `MAL-`
are malicious packages and always `critical`.

Requests use the [outbound HTTP settings](outbound-http.md) of the CLI. NuGet itself reads the proxy
from its own configuration and environment.

### Licenses

The check reads the SPDX expression in the package. For `MIT OR GPL-3.0-only`, one permitted side
is enough. For `AND`, both must be permitted. A deny list applies to both parts of `AND` and to the
license before `WITH`. If you want to permit a license only with an exception, put the pair into `licenses.allow`, such as
`GPL-2.0-only WITH Classpath-exception-2.0`. The pair is then permitted even if `licenses.deny` has the license alone.
A deny list also covers `X+` if it names `X`, and the old names `GPL-3.0` and `GPL-3.0+` if it names
`GPL-3.0-only` and `GPL-3.0-or-later`. `denied-license` means that the lists do not permit the expression, or that a list is set and
the expression is not valid.
`unknown-license` means that there is no expression. The audit does not read license files.

### Signatures

The audit verifies that the content of a package matches its signature and that the certificate chain is
valid. Then it compares the signer with [`trustedSigners`](https://learn.microsoft.com/en-us/nuget/consume-packages/installing-signed-packages)
in the NuGet configuration. This is the same configuration that the
[Robot uses to verify packages](https://docs.uipath.com/robot/standalone/latest/admin-guide/package-signature-verification).
For a repository signature, the owners must match as in NuGet. The audit also compares the `serviceIndex` of the entry with the
address in the signature, which NuGet does not do.

- `invalid-signature` is a changed or damaged package. It is reported in every mode except `off`.
- `unsigned-package` and `untrusted-signer` appear if `signatureValidationMode` is `require`, or if the policy says so.

On Linux and macOS, the audit reports all of these packages. NuGet would stop at the first one, so the audit restores with
a temporary copy of the configuration that does not require signatures. Without `--configfile` the copy combines the settings of
the user and the machine. The audit also turns the
[verification of NuGet](https://learn.microsoft.com/en-us/dotnet/core/tools/nuget-signed-package-verification) off for this restore.
On Windows, NuGet always verifies. A changed package in a project therefore stops the restore there. The audit ends with exit code 2 and
names the first refused package. In a feed scan, the process that needs it is under **Not checked**.

Know the limits.

- The audit does not ask whether a certificate was revoked, because that needs the network.
- Outside Windows it uses the list of roots that the .NET SDK contains. macOS refuses some old
  timestamp certificates. Packages with an expired certificate then show **signed, not verified**.
  `dotnet nuget verify` gives the same result there. Use Windows or Linux for a check that decides.
- The result on Windows and with the Robot's own configuration is not verified yet. See
  [Robot compatibility](robot-compatibility.md#dependency-audit).

### Versions

`prerelease-version` is a resolved prerelease. `floating-version` is a version in `project.json` such as
`1.*`, for which each restore can pick another package. In a feed scan, each process with such a version gets its own finding.

### Feeds

NuGet records the feed next to each package that it installs. `unapproved-feed` compares that address with
`feeds.approved`. A package that was already in a folder given with `--cache` keeps the record
from its first restore, so use a new folder for an audit. For a folder, list its full path, such as `C:/Packages/*`. NuGet
records the full path even if your configuration has a relative one.

The path of a web address is case-sensitive, because `/Team/` and `/team/` can be two feeds. The case of its host and of a
folder does not count. If an entry starts with a wildcard, write the host in lower case, as in `*.example.com/Team/*`.
A slash at the end of a path makes no difference, but one at the end of a query such as `?feed=team/` does.

The report shows the name and the host of a feed. It never shows the full address, because some feeds
put an access key into it.

### Dependency confusion

If a private and a public feed both have an ID, [NuGet can take the package from either one](https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping).

- `dependency-confusion` means that a package came from a private feed, and a public feed in your
  configuration also has the ID, but with different content. A stranger may own it there.
- `available-public-id` means that the ID is free on nuget.org.

A copy of a public package is not private, so a mirror or a local folder with copies causes no finding. The audit recognizes a copy
in two ways, also if `signatures.mode` is `off`.

1. The repository signature names a public feed, and that feed
   [confirms the certificate](https://learn.microsoft.com/en-us/nuget/api/repository-signatures-resource). nuget.org does.
   This also works where the computer does not trust an old certificate. A signature that only says that it is from
   nuget.org is not enough, and neither is a certificate that a private feed shares with a public one.
2. The public feed has the same version with the same content. The audit downloads that version to compare it, without the signatures.

The second way covers mirrors of the UiPath feed, which does not name its certificates, and unsigned packages. It can download a lot. If you trust
the mirror or folder, add its address to `confusion.publicFeeds`. If a comparison fails, or if a signature names nuget.org and
nuget.org is not one of the feeds that answered, the package is **not checked**.

The audit asks only feeds in the NuGet configuration that match `confusion.publicFeeds`. They learn the IDs that it asks for.

[Package source mapping](https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping)
does not remove a finding. The report mentions it if it covers the ID. NuGet follows the mapping, but it is
not verified that Studio and the Robot do.

`similar-id` is an ID that differs from a known one by one letter, by two swapped letters or only by
separators, such as `UiPath.Sytem.Activities`.

### Capabilities

The table lists what the assemblies of each package can do, from their metadata.

| Name | Meaning |
| --- | --- |
| `p-invoke` | Declares a call into a native library or loads one with `NativeLibrary`. |
| `process-start` | Refers to `Process.Start` or to `Shell` of Visual Basic. |
| `dynamic-loading` | Refers to a method that loads an assembly from a file, a name or bytes, such as `Assembly.Load`. |
| `native-code` | The file is native code, so nothing else is known. |

This is a list for a review, not a verdict. Many good packages do all of this. An empty entry proves
nothing, because code can use reflection to hide a call. `Type.GetType` is not in the list. It can load an assembly by its name,
but most packages use it for types that are already there.

## Audit a feed

`--feed` takes a folder with `.nupkg` files or the name of a source in the NuGet configuration. A folder is read
with its subfolders. From a server the audit takes the newest version of up to 1000 packages, and it needs a
[NuGet V3](https://learn.microsoft.com/en-us/nuget/api/overview) feed with search. If the server lists more packages than the audit
could read, the audit is incomplete. For a process package, the audit
also resolves the dependencies. One package that fails does not stop the others.

Confusion and feed checks apply to dependencies. A library in the feed gets them if a process in the same feed depends on it.

For the feed of an Orchestrator tenant or folder, the documentation of UiPath does not name the protocol.
Download the packages and scan the folder. A direct scan is [not verified](robot-compatibility.md#dependency-audit).

### Credentials

Feed credentials come from
[`packageSourceCredentials`](https://learn.microsoft.com/en-us/nuget/reference/nuget-config-file#packagesourcecredentials)
or from the environment variable `NuGetPackageSourceCredentials_<name>`. They are sent only to the server of their feed,
and only over HTTPS or to this computer. They appear in no report, message or log. Credential providers
work for the restore, but not for the requests that the audit makes itself.

## Work offline

On a computer with internet access, create a snapshot of the advisories. Move it and a folder with all
packages to the closed network.

```sh
super deps audit ./Orders --configfile ./nuget.config --cache ./packages
super deps snapshot ./advisories
# On the closed network
super deps audit ./Orders --configfile ./nuget.config --offline ./advisories --packages ./packages
```

With `--offline` the audit creates no HTTP client, and NuGet restores only from the folder. Tests run the command with
a proxy that records every connection. On Windows, NuGet asks Windows to check signatures during the
restore. That Windows never opens a connection for it is not verified.

An offline audit cannot ask the public feeds. It is therefore incomplete until you turn
`confusion.exists` and `confusion.available` off in the policy for closed networks. The snapshot
records its date and the hash of each file, which finds a damaged copy. It does not prove who made it.

The data belongs to others. Advisories of GitHub are under
[CC BY 4.0](https://github.com/github/advisory-database/blob/main/LICENSE.md), and the OpenSSF list of
[malicious packages](https://github.com/ossf/malicious-packages) is under Apache 2.0. `snapshot.json` names both.

## GitHub code scanning

`--sarif` writes SARIF 2.1.0. Each finding points to the line of the direct dependency in `project.json`. Set
`--repository` to the root of the checkout if the project is in a subfolder.

```yaml
- run: super deps audit ./robots/Orders --configfile ./nuget.config --repository . --sarif deps.sarif
- uses: github/codeql-action/upload-sarif@<full commit SHA>
  if: always() && hashFiles('deps.sarif') != ''
  with:
    sarif_file: deps.sarif
    category: super-deps-orders
```

Tests validate the file against the official schema and check the
[fields that GitHub documents](https://docs.github.com/en/code-security/reference/code-scanning/sarif-support-for-code-scanning).
An upload to GitHub is [not verified](robot-compatibility.md#dependency-audit). Accepted findings are left out, so GitHub closes
their alerts. Checks that did not run are in `toolExecutionNotifications`. GitHub does not show them, so use the exit code.

## In Studio

Two [Workflow Analyzer rules](security-rules.md) give an early warning without the command line.
[SUPER-SUP-001](security-rules.md#super-sup-001) checks feeds in a `nuget.config` next to the project, and
[SUPER-SUP-002](security-rules.md#super-sup-002) finds prerelease versions in production projects.

## Refresh the data

For maintainers. The [recorded answers](../tests/Super.Cli.Tests/Data/README.md) of OSV and nuget.org have their own
instructions. [known-ids.txt](../src/Super.Cli/Dependencies/known-ids.txt) has the IDs for `similar-id`. Refresh the
UiPath part from the search service of the Official feed.

```bash
feed=https://pkgs.uipath.com/official/index.json
search=$(curl -fsSL "$feed" | jq -r '[.resources[] | select(."@type" | startswith("SearchQueryService"))][0]."@id"')
for skip in $(seq 0 100 1500); do
  curl -fsSL "$search?q=&skip=$skip&take=100&prerelease=true&semVerLevel=2.0.0" | jq -r '.data[].id'
done | grep -i '^uipath' | sort -fu
```

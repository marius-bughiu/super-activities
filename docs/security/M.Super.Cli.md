# M.Super.Cli

The `super` command runs on a build machine or a developer's computer. It is not part of a Robot job. This page has the facts for
all [commands](../cli.md).

## Destinations

| Command | Destination | What is sent |
| --- | --- | --- |
| `super jobs` | Orchestrator, as described for [M.Super.Extensions.Core](M.Super.Extensions.Core.md#destinations). By default `https://cloud.uipath.com`. | A read request for the jobs of one folder |
| `super sbom` | The package feeds in the file for `--configfile`, or else in the NuGet settings of the user and the machine | IDs and versions of the packages in the project, and the sign-in for the feed |
| `super sbom` | The servers that the certificates of signed packages name, for revocation checks | Requests by NuGet about these certificates |
| `super deps audit` | The same feeds, and the addresses that they name for packages and advisories | IDs and versions of the packages, IDs that it looks up in public feeds, and the sign-in for each feed only to that feed |
| `super deps audit` | `https://api.osv.dev`, unless the [policy](../dependency-audit.md#policy) turns it off | IDs and versions of the dependencies. It leaves out the IDs in `advisories.privateIds`. |
| `super deps snapshot` | `https://osv-vulnerabilities.storage.googleapis.com` and `https://api.nuget.org` | A request for the public list of advisories |
| `super access grants` | Orchestrator | [Read requests](../access-report.md) for the folders, accounts, roles and assets that you name |
| `super trace` and `super mcp` | `https://api.applicationinsights.io` or `https://api.loganalytics.azure.com` | One query with the job key, and a token of [Entra ID](../trace-command.md#application-insights-and-log-analytics). Tokens for Log Analytics name `https://api.loganalytics.io` |
| `super trace` and `super mcp` | The Tempo or Jaeger server in `--source` | The job key as a trace ID or a search, and the header in `SUPER_TRACE_AUTHORIZATION` |
| `super trace` and `super mcp` with an Azure source | The sign-in service of the identity: Entra ID, the metadata address of the machine, or the Azure CLI | What the [Azure library](M.Super.AppInsights.Activities.md#destinations) needs for a token |
| `super scan --repos` | The Git servers in your list | A request of your local `git` for the newest commit, with the sign-in from its credential helper |
| `super scan --feed` with the name of a feed | This feed | Requests for the list and the newest version of each package, and the sign-in for this feed |
| `super scan --uip` | The hosts that your UiPath CLI uses, such as its package feeds | What the UiPath CLI needs to restore the packages of each project. Super itself sends nothing. |
| `super scan` of folders and packages, `super verify`, `super inject`, `super sarif`, `super diff`, `super digest`, `super provenance`, `super deps agent-docs`, `super guard`, `super policy`, `super audit verify`, `super access usage-report` | None | Nothing |

Links to `https://osv.dev` and `https://github.com` in a report are only text. No command requests them.

- Without `--configfile`, `super sbom` and `super deps` read the NuGet settings of the user and the machine, and a `nuget.config` in the root
  of the system drive if there is one. They read none from the project or from the temporary folder.
  Tests check the temporary folder for [`super sbom`](../../tests/Super.Cli.Tests/SbomCommandTests.cs) and
  [`super deps audit`](../../tests/Super.Cli.Tests/Dependencies/SignatureTests.cs).
- `super sbom --offline` uses only the local folder that you name and turns off the requests about certificates.
  `super deps audit --offline` uses only the snapshot and the package folder.
- `super deps audit` restores packages like `super sbom` and can cause the same requests about certificates.
- `super jobs`, `super deps`, `super access`, `super trace` and `super scan --feed` use the [proxy of the machine](M.Super.Extensions.Core.md#proxy) or the one in `SUPER_EXTENSIONS_OUTBOUND_HTTP`.
  A restore uses the proxy in the [NuGet settings](https://learn.microsoft.com/en-us/nuget/reference/nuget-config-file#config-section)
  or in the variable `http_proxy`, or else the proxy of the machine.
- `super sbom`, `super deps audit` and `super deps agent-docs` start `dotnet` and turn off its telemetry. The last one gives it only a local folder.
- `super verify` and `super inject` start the local `git` if you pass `--repos`. They never fetch or push. Your own Git hooks
  run on a commit.
- `super diff` and `super provenance` start it to read commits. They turn off the network access of Git, so Git loads no missing file.
  `super scan` reads a local repository in the same way. It clones a remote one over HTTPS or SSH, without hooks and without a checkout.

## Data

- `jobs` prints the ID, key and state of each job.
- `sbom` reports package names, versions, licenses, DLL names and hashes. `sarif` converts the results of the Workflow Analyzer.
- `verify` prints file and activity names. The preview of `inject` prints changed lines, which can contain values from the
  workflow. Keep it out of shared logs.
- `diff` and `digest` print names, properties and values of a workflow. They [hide a value that looks like a secret](../diff.md#untrusted-content-and-secrets),
  but no check finds every one.
- `provenance check` prints the paths and hashes of files that a coding agent wrote, the names of these agents, and who reviewed the files.
- `scan` writes an inventory of your processes: hosts, package versions, Super settings, analyzer findings and the places of
  hardcoded secrets. It leaves out the secrets. **An attacker can use this report**, so [keep it confidential](../scan.md).
- `deps audit` prints packages, licenses, signers and findings, and the names of internal packages.
- `deps agent-docs` prints the names of documentation, skills and files such as `hooks.json` and `plugin.json`, and the rule of each finding.
  It repeats their text only with `--show-text` and `--diff`. That output is for a person and not for an agent.
- `access` writes who can use which folder and asset, and which systems a process used. It never reads the value of an asset.
- `trace` prints activity names, faults and exception messages of a job. It [filters them again](../trace-command.md), but text in an
  unusual form can get through.
- `super mcp` gives the same results to a coding agent, and so to **the provider of its model**. No group of tools is on by default,
  and the tools only read.
- `guard` prints whether a command may run. `policy` and `audit verify` print IDs, versions, hashes and problems.
- The tool sends no telemetry.

## Local files

`inject` changes workflows and `project.json`. The other commands never replace an existing file. The
[file inventory](local-artifacts.md#command-line-tool) has the details.

| Command | Writes |
| --- | --- |
| `sbom`, `sarif`, `diff`, `digest`, `provenance check`, `deps audit`, `deps agent-docs`, `policy sign`, `access grants` | The files that you name |
| `deps snapshot` | `snapshot.json`, `nuget-advisories.json` and `osv-nuget.zip` in the folder that you name |
| `access usage-report` | `entitlements.csv`, `integration-map.csv`, `unused-access.csv`, `observed-inventory.json` and `report.json` in the folder that you name |
| `scan` | The files that you name. On Linux and macOS only your account can read them. |
| `guard` | [Audit records](local-artifacts.md#agent-audit-files) `super-agent-*.jsonl` |
| `jobs`, `verify`, `trace`, `mcp`, `audit verify` | Nothing |

`sbom` uses a temporary folder `super-sbom-*`, `deps audit` one named `super-deps-*` and `deps agent-docs` one named `super-agent-docs-*`. They delete it. `scan` keeps clones, downloaded packages and copies of projects in `super-scan-*` until it ends.
The .NET SDK writes the list of resolved packages there, in
`project.assets.json`. Super adds a `global.json`, so the SDK does not use one from a folder above.
If the NuGet settings require signatures or name trusted signers, `deps audit` also writes a copy of them there, `restore.config`. **The copy has the
sign-ins for feeds that are in the settings.** A password that comes from an environment variable does not get into it.

The tables `default-policy.json`, `known-agents.json`, `known-ids.txt` and `uip-commands.json` are part of the tool and are never written.

## Secrets

Pass them only in the environment. The tool has no option for a secret, so none ends up in your shell history.

| Variable | Used for |
| --- | --- |
| `SUPER_ORCHESTRATOR_CLIENT_ID`, `SUPER_ORCHESTRATOR_CLIENT_SECRET` | Sign-in of an external application |
| `SUPER_ORCHESTRATOR_PAT` | Personal access token instead |
| `SUPER_EXTENSIONS_PROXY_PASSWORD` | The proxy in `SUPER_EXTENSIONS_OUTBOUND_HTTP` |
| `HTTPS_PROXY`, `HTTP_PROXY`, `ALL_PROXY` | The proxy of the machine. The address can contain a user name and password. |
| `NuGetPackageSourceCredentials_<feed>` | Sign-in for a private feed. NuGet reads it, and `deps audit` and `scan` send it to this feed only. |
| `SUPER_TRACE_AUTHORIZATION` | The `Authorization` header for Tempo or Jaeger. It goes only to the server in `--source`. |
| `AZURE_CLIENT_SECRET`, `AZURE_CLIENT_CERTIFICATE_PATH` with `AZURE_TENANT_ID` and `AZURE_CLIENT_ID` | A service principal for an Azure source |
| A name that you choose | The key and its password for `super policy sign`, with `--key-env` and `--password-env` |

`super policy sign` can also read the key from the PEM file in `--key`. `SUPER_TRACE_API_KEY` stops `super trace` for an Azure source, because
Microsoft retires these keys. `SUPER_TRACE_BACKEND`, `SUPER_TRACE_SOURCE` and `AZURE_TOKEN_CREDENTIALS` choose a source and
a sign-in and hold no secret.

## Permissions

- Read access to the projects, and write access for `inject`.
- In Orchestrator, read access to jobs in the folder. See [the guide](../cli.md#list-orchestrator-jobs). `super access grants` also needs
  [read access to users, roles and assets](../access-report.md).
- For `super scan --repos`, read access to the repositories, through the credential helper of Git.
- For `super trace`, a role that can read this one resource or trace server. Give the identity of a coding agent nothing else.
- `super guard` needs write access to its audit folder.

## Cryptography

SHA-256 for checksums and fingerprints in reports. [SHA-1](cryptography.md#sha-1-in-spdx-reports) only where the SPDX format requires it.

- `super policy` signs and checks with ECDSA and RSA. It reads a PEM private key and does not write one.
- `super audit verify` checks ECDSA and RSA signatures, CMS time stamps and their X.509 certificates.
- `super deps audit` checks the CMS signature of a package and the X.509 certificates in it.
- TLS protects each connection.

The libraries for Orchestrator are the ones of [M.Super.Extensions.Core](M.Super.Extensions.Core.md#cryptography).

## When it fails

It fails closed. The exit code is 0 for success, 1 if a check found something and 2 for an error. `inject` plans every edit
before it changes the first file. It stops the whole batch before preview or write if a project explicitly
targets Windows-Legacy or the planned result contains [incompatible App Insights and Extensions pins](../cli.md#try-one-project).
`verify` reports either problem in `project.json`. Both commands skip libraries.
Even for one selected project, they read nested `project.json` files along each
XAML entry path to check whether a Windows-Legacy project also lists that workflow.
They reject links and files over 32 MiB. This check stays below the selected
project and never searches unrelated folders or follows other entries in a nested manifest.
If two paths differ only in case or Unicode composition, the check lists names in
the affected folders on the selected path to distinguish separate entries. Invalid
Unicode in an entry path stops planning without printing the value.
`inject` rejects edits that would put a file over the 32 MiB read limit, since rollback
must read the edited file. If a write fails, it tries to undo the others and lists the files that it could not restore.

- `super deps audit` has the exit code 3 if a source did not answer, so an incomplete audit never looks like a clean one.
- `super scan` and `super deps agent-docs` have the exit code 3 if they could not read everything.
- `super trace` has the exit code 3 if it found nothing or read only a part.
- `super guard` denies a command that it does not know unless your policy says `ask`, and every command if it cannot write the audit record. **It sees only the
  commands that the agent runs through its shell tool.** Read [its limits](../agent-guard.md#limits).

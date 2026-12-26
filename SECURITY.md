# Security policy

## Report a vulnerability privately

[Report a vulnerability on GitHub](https://github.com/marius-bughiu/super-activities/security/advisories/new).
Sign in and choose **Security → Report a vulnerability** on this repository. Use this private
channel for suspected vulnerabilities in Super Activities packages, source, tools or release
workflows. Keep details and proposed fixes out of public issues and pull requests while the
maintainer investigates.

Include the affected package and version or commit, the Studio and Robot versions, project
type and .NET runtime if relevant. Explain the impact and give minimal steps to reproduce it
with synthetic data. Remove credentials, tokens, connection strings, tenant details and personal
data from logs, screenshots and workflows, even in a private report.

Report issues in UiPath products directly to [UiPath Security](https://www.uipath.com/legal/trust-and-security/report/security-issue).
If a Super package is also affected, send a separate private report here. Use the
[public issue forms](https://github.com/marius-bughiu/super-activities/issues/new/choose) for
ordinary bugs and feature requests.

## Supported versions

Security support covers the latest stable NuGet release of each package independently.
Older versions and prereleases do not receive backports. Reports on any version or on
`main` are welcome. A fix may require upgrading to a new major version.

| Package | Supported release |
| --- | --- |
| [M.Super.Activities](https://www.nuget.org/packages/M.Super.Activities/) | 1.0.1 |
| [M.Super.Audit.Activities](src/Super.Audit.Activities) | Unreleased |
| [M.Super.Banking.Activities](src/Super.Banking.Activities) | Unreleased |
| [M.Super.Calendar.Activities](src/Super.Calendar.Activities) | Unreleased |
| [M.Super.CodingAgents.Activities](src/Super.CodingAgents.Activities) | Unreleased |
| [M.Super.Config.Activities](src/Super.Config.Activities) | Unreleased |
| [M.Super.Coordination.Activities](src/Super.Coordination.Activities) | Unreleased |
| [M.Super.Data.Activities](src/Super.Data.Activities) | Unreleased |
| [M.Super.DataProtection.Activities](src/Super.DataProtection.Activities) | Unreleased |
| [M.Super.Diagnostics.Activities](src/Super.Diagnostics.Activities) | Unreleased |
| [M.Super.Edi.Activities](src/Super.Edi.Activities) | Unreleased |
| [M.Super.Governance.Activities](src/Super.Governance.Activities) | Unreleased |
| [M.Super.Guardrails.Activities](src/Super.Guardrails.Activities) | Unreleased |
| [M.Super.Http.Activities](src/Super.Http.Activities) | Unreleased |
| [M.Super.Json.Activities](src/Super.Json.Activities) | Unreleased |
| [M.Super.Mcp.Activities](src/Super.Mcp.Activities) | Unreleased |
| [M.Super.Messaging.Activities](src/Super.Messaging.Activities) | Unreleased |
| [M.Super.Messaging.Kafka.Activities](src/Super.Messaging.Kafka.Activities) | Unreleased |
| [M.Super.Messaging.RabbitMQ.Activities](src/Super.Messaging.RabbitMQ.Activities) | Unreleased |
| [M.Super.Messaging.ServiceBus.Activities](src/Super.Messaging.ServiceBus.Activities) | Unreleased |
| [M.Super.OpenTelemetry.Activities](src/Super.OpenTelemetry.Activities) | Unreleased |
| [M.Super.SecOps.Activities](src/Super.SecOps.Activities) | Unreleased |
| [M.Super.Siem.Activities](src/Super.Siem.Activities) | Unreleased |
| [M.Super.Testing.Activities](src/Super.Testing.Activities) | Unreleased |
| [M.Super.Extensions](https://www.nuget.org/packages/M.Super.Extensions/) | 1.0.1 |
| [M.Super.Extensions.Abstractions](src/Super.Extensions.Abstractions) | Unreleased |
| [M.Super.Extensions.Core](src/Super.Extensions.Core) | Unreleased |
| [M.Super.AppInsights.Activities](https://www.nuget.org/packages/M.Super.AppInsights.Activities/) | 1.0.1 |
| [M.Super.Cli](docs/cli.md) | Unreleased |

Support describes which versions the maintainer assesses for fixes. Changes on `main` may
still await release. Check the [release notes](https://github.com/marius-bughiu/super-activities/releases)
and [published advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
before deploying an upgrade.

## Verify a release

For releases produced with [the attestation workflow](.github/workflows/release.yml),
download the original package, symbols, CycloneDX 1.6 inventory and two Sigstore bundles
from the [GitHub release](https://github.com/marius-bughiu/super-activities/releases).
The older 1.0.1 packages predate these attestations.

Use a recent [GitHub CLI](https://cli.github.com/manual/gh_attestation_verify) and the .NET SDK.
From a full clone with release tags, pick the package version and check the successful
**Release** run. For a [train](CLAUDE.md#release-trains), use the member tag that triggered
that run as `source_tag`. It must be one of the reviewed tags at the same commit, even if it
names a different package. This Bash example uses illustrative values.

```bash
set -euo pipefail
repo=marius-bughiu/super-activities
id=M.Super.Extensions
version=2.0.0
tag="$id-v$version"
source_tag="$tag"
commit="$(git rev-parse "refs/tags/$tag^{commit}")"
test "$commit" = "$(git rev-parse "refs/tags/$source_tag^{commit}")"
base="$id.$version"
dir="$(mktemp -d)"
gh release download "$tag" --repo "$repo" --dir "$dir"
cd "$dir"
checks=(--repo "$repo" --signer-workflow "$repo/.github/workflows/release.yml"
        --source-ref "refs/tags/$source_tag" --source-digest "$commit" --deny-self-hosted-runners)
for file in "$base.nupkg" "$base.snupkg" "$base.cdx.json"; do
  gh attestation verify "$file" "${checks[@]}"
done
gh attestation verify "$base.nupkg" "${checks[@]}" --predicate-type https://cyclonedx.org/bom
```

The default predicate verifies SLSA build provenance. The final command verifies the
separate CycloneDX claim. For an offline copy add `--bundle "$base.provenance.sigstore.json"`
or `--bundle "$base.sbom.sigstore.json"` to the corresponding command. The CLI's online
lookup also checks current repository ownership. Bundles record ownership at signing time.

NuGet.org adds a repository signature, which changes the archive digest. For a Gallery
download, verify that signature, then check **each DLL** against the same workflow and tag.
This leaves out scripts. Take the [event log script](docs/event-log.md#set-up-a-robot-machine) from the
original package of the GitHub release, whose attestation covers every file.
Continue in the same shell with an example for Extensions.

```bash
mkdir gallery
lower="$(printf %s "$id" | tr '[:upper:]' '[:lower:]')"
v="$(printf %s "$version" | tr '[:upper:]' '[:lower:]')"
curl -fsSLo "gallery/$base.nupkg" "https://api.nuget.org/v3-flatcontainer/$lower/$v/$lower.$v.nupkg"
dotnet nuget verify --all "gallery/$base.nupkg"
unzip -p "gallery/$base.nupkg" lib/net6.0/Super.Extensions.dll > Super.Extensions.dll
gh attestation verify Super.Extensions.dll "${checks[@]}"
gh attestation verify Super.Extensions.dll "${checks[@]}" --predicate-type https://cyclonedx.org/bom
```

For another package, use the paths of all `file` components in its verified `.cdx.json`.
For the [Super CLI](docs/cli.md), check all three DLLs under `tools/net10.0/any/`,
including the bundled Core and Abstractions assemblies. Each file has a SHA-256 digest.
The inventory follows the packed dependencies through the
locked build graph, including sibling release pins. A Robot's host assemblies, project
dependencies and runtime version choices can differ. The [release verifier](tools/release-checks/verify.py)
also checks that the signed inventory matches the JSON asset and the Gallery DLLs match
the original build byte for byte. See the [package signing decision](docs/package-signing.md).
Stop installation if any check fails and [report discrepancies privately](#report-a-vulnerability-privately).

## Security review pack

The [security review pack](docs/security/README.md) has one page for each package. A page lists the connections, data,
local files, secrets and permissions of the package and says what happens when something fails. The pack also contains a
threat model, a [hardening checklist for Robot machines](docs/security/host-hardening.md) and a
[control mapping](docs/security/control-mapping.md).

## Cryptography

The [cryptography inventory](docs/security/cryptography.md) lists every algorithm in shipped code
with its key, its implementation and where it runs. Super is not FIPS validated or certified.

## If workflow data has already been sent

Turn off argument capture in both Debug and Runtime. Follow the [telemetry remediation guide](docs/telemetry-remediation.md)
to count matching events without displaying values, restrict access, rotate credentials and
review data removal. Updating the package leaves earlier telemetry in place.

Use the [changelog](CHANGELOG.md) and [repository advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
to check versions for each package. Check deployed processes directly. A Studio project can
pin a dependency even after you upgrade its parent package.

## Response targets

The maintainer aims to meet these targets in calendar days from receiving the private report.

| When | What to expect in the private report |
| --- | --- |
| Within 7 days | Acknowledgement and any requests for missing details |
| Within 21 days | Initial assessment of impact, affected versions and next steps |
| Within 90 days | For a confirmed vulnerability, a fixed release or an advisory with mitigations |

If a target slips, the maintainer will explain the delay and give the next update date
in the private thread. Please coordinate disclosure there. The maintainer will discuss
timing and credit with the reporter before publication.

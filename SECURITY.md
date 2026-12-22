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
| [M.Super.Extensions](https://www.nuget.org/packages/M.Super.Extensions/) | 1.0.1 |
| [M.Super.AppInsights.Activities](https://www.nuget.org/packages/M.Super.AppInsights.Activities/) | 1.0.1 |

Support describes which versions the maintainer assesses for fixes. Changes on `main` may
still await release. Check the [release notes](https://github.com/marius-bughiu/super-activities/releases)
and [published advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
before deploying an upgrade.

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

# Test data

No test uses a live service.

| Path | Source | License |
| --- | --- | --- |
| `advisories/osv-*.json` | [api.osv.dev](https://google.github.io/osv.dev/api/), read on 2026-12-24, without details, references and credits | [CC BY 4.0](https://github.com/github/advisory-database/blob/main/LICENSE.md), GitHub Advisory Database |
| `advisories/nuget-*.json` | [api.nuget.org](https://learn.microsoft.com/en-us/nuget/api/vulnerability-info), read on 2026-12-24, reduced to a few packages | [CC BY 4.0](https://github.com/github/advisory-database/blob/main/LICENSE.md), GitHub Advisory Database |
| `sarif-2.1.0/sarif-schema-2.1.0.json` | [oasis-tcs/sarif-spec](https://github.com/oasis-tcs/sarif-spec/blob/d428b42f8d4770c02cad2978d55b17252462eb2b/sarif-2.1/schema/sarif-schema-2.1.0.json) with Errata 01, unmodified | Copyright OASIS Open. Copies are permitted with the [notice](sarif-2.1.0/NOTICE) of the specification. |
| `scan/uip-rpa-analyze.json` | Output of `uip rpa analyze` 1.208.0 for a project of this repository, recorded by the [UiPath project checks](../../../docs/robot-compatibility.md#reproduce-the-cli-checks) | MIT, as this repository |
| `trace/**` | Written for these tests. No real job, project or secret. | This repository |
| `Review/*.xaml` | Written for these tests. `Framework.xaml` has the shape of a transactional process and copies nothing from the UiPath template. | MIT, as this repository |

The packages do not contain these files.

## Refresh the advisories

Run this in `advisories`. The tests name the advisory `GHSA-8g4q-xg66-9fp4`, so keep it.

```bash
curl -fsS https://api.osv.dev/v1/querybatch -d '{"queries":[
  {"package":{"name":"System.Text.Json","ecosystem":"NuGet"},"version":"8.0.4"},
  {"package":{"name":"System.Text.Json","ecosystem":"NuGet"}},
  {"package":{"name":"UiPath.System.Activities","ecosystem":"NuGet"},"version":"25.10.0"},
  {"package":{"name":"UiPath.System.Activities","ecosystem":"NuGet"}}]}' | jq . > osv-querybatch.json
curl -fsS https://api.osv.dev/v1/vulns/GHSA-8g4q-xg66-9fp4 |
  jq 'del(.details,.references,.credits)' > osv-GHSA-8g4q-xg66-9fp4.json
curl -fsS --compressed https://api.nuget.org/v3/vulnerabilities/index.json | jq . > nuget-vulnerabilities.json
curl -fsS --compressed "$(jq -r '.[0]."@id"' nuget-vulnerabilities.json)" |
  jq '{"system.text.json", "newtonsoft.json"}' > nuget-base.json
```

`nuget-update.json` is an empty page, which nuget.org sends as a list.

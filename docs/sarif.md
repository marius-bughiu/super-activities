# Workflow Analyzer results in SARIF

Use `super sarif` when you already have an analyzer report and its source
checkout. It converts the report locally without running the workflow, loading
activity packages or contacting a tenant. The separate analysis step can
restore packages and load rules. Run that step only on trusted inputs.

## Analyze one project

Install the [Super CLI](cli.md#try-one-project) and pin `@uipath/cli` and
`@uipath/rpa-tool` to `1.208.0`. Use a Windows runner for Windows projects.
Portable projects also work on Linux and macOS. From the repository root in
Bash, run the following with a new output path.

```sh
set -eu
export UIPATH_CLI_DISABLE_VERSION_SYNC=1
raw=$(mktemp)
trap 'rm -f -- "$raw"' EXIT
uip rpa analyze "$PWD/Orders" --log-level info --output json > "$raw"
super sarif Orders --input "$raw" --repository "$PWD" --output orders.sarif
```

Pass a folder or `project.json`. Omit `--repository` if the project is
the checkout root. Without `--output`, the CLI writes SARIF JSON to stdout.
A successful conversion exits 0 even when it reports errors. Invalid
options, incomplete analysis, unknown formats, mismatched source files
and write failures exit 2. A new report never overwrites an existing file.
Treat reports as private until reviewed. Messages, suggested fixes and
activity names may contain business data or paths.

For CI, see the [GitHub action and Azure Pipelines example](../.github/actions/super-sarif).
The GitHub upload job needs `security-events: write`. Set a unique, stable
`category` per project. Use `upload: 'false'` for conversion alone. See
[import instructions](sarif-import.md) for private repositories, Azure DevOps,
SonarQube Server and DefectDojo.

## Which policy ran

The [UiPath CLI](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-rpa-analyze)
uses a published Automation Ops policy from the signed-in tenant first. A
published policy overrides a requested file and ignored rules. Otherwise the
analyzer can apply a supplied policy or use the compiler's defaults.

Set `--policy` to an independently confirmed, nonsecret label such as
`ops:orders-2026.12`. The label appears in `runs[0].properties.effectivePolicy`.
It defaults to `unknown` because the report does not identify the effective
policy. The option only records provenance. It cannot change which rules run.
The label can contain up to 128 ASCII letters, digits and `._:-` and must
start with a character other than `-`.

In a signed-out 1.208.0 test, specifying just `ST-PRR-004` as an error in
`RuleConfig.json` changed the default delay warning to one error with each of
`Studio`, `AutomationOps` and `Default` on separate clean projects. The
`Default` run also warned that the file would be ignored. Verify behavior
with a known rule before labeling a policy. Tenant precedence was not
exercised in that test.

## Observed JSON contract

The finding fields have no version marker. The following observations are
from 1.208.0. Test the parser against captured reports before upgrading the
pinned tools. The converter reads UTF-8 or BOM-marked UTF-16, up to 32 MiB per file.

- Normal analysis has `Result=Success`, `Code=Analyze` and `Data.Success=true`.
  With `--stop-on-rule-violation`, an error or critical finding can produce exit 1
  with `Result=Failure`, `Code=AnalyzeRuleViolation`, `ErrorCode=execution_failed`
  and `Data.Success=false`. Convert that complete report before enforcing the
  original exit status if using the analyzer as a gate. Other failures stop conversion.
- `Data.Summary` counts Critical, Error, Warning, Information and Verbose.
  Counts must match `Data.Findings`, including an empty array in a clean run.
  Duplicate JSON keys, unknown levels and missing required fields fail conversion.
- A signed-out run of `uip rpa analyzer-rules list` required sign-in.
  Actual `uip rpa analyze` runs against [the Robot fixtures](robot-compatibility.md)
  did report package-supplied `SUPER-001` on a missing initializer alongside
  built-in rules. Distribution and execution of any other custom rule should
  be verified with a known failing project.

| Finding fields | Interpretation |
| --- | --- |
| `ErrorCode`, `RuleName` | Rule ID and title. One SARIF rule per ID. An absent title falls back to the ID. |
| `Level` | Critical and Error map to `error`, Warning to `warning`, Information to `note` and Verbose to `none`. |
| `Description`, `Recommendation`, `DocumentationLink` | Literal result text, rule help and optional HTTPS link. Per-file statistics and varying recommendations stay on individual findings. Help URIs with user info or query parameters are omitted. |
| `FilePath` | Absolute file or project directory, or project-relative path such as `project.json`. Use the same checkout for both steps. |
| `ActivityIdRef`, `ActivityDisplayName` | Designer ID and label. Either may be empty. A repeated-name warning supplied an ID alone. |
| `AnalyzerItemType`, `AnalyzerItemName` | Optional detail, for example `Dependency` and a package ID for `ST-USG-010`. |
| `WorkflowDisplayName` | Can be empty. Source paths identify workflows. |

For the [Studio.CommandLine.exe dictionary](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-workflow-analyzer)
use `--studio` explicitly. This adapter reads `ErrorSeverity`, `URL` and
`Item.Type` / `Item.Name` and accepts `Info`. A missing Studio rule ID gets
`UIPATH-ANALYZER`. It requires a source path and description. Tests use
documented examples and synthetic data. Live desktop export is unverified.
The grouped `.local/.analysis` format is unsupported.

## Locations and repeated runs

The [XAML reader](../src/Super.Cli/XamlWorkflow.cs) locates the activity's
opening element by exact, unique designer ID. The SARIF region spans the
qualified element name in UTF-16 columns. If the analyzer supplies no ID, a
unique explicit display name also works. A stale ID, duplicate match, absent
label or unparseable workflow yields a file-level finding on the actual
file. The converter anchors it to the start of line 1 for GitHub, sets
`properties.locationKind` to `file` and labels the message. Project findings
point to `project.json`. Missing files, links inside the project and paths
outside the selected project or repository fail conversion.

SARIF 2.1.0 uses escaped, repository-relative paths. The
`superActivity/v1` partial fingerprint hashes the rule ID, file, activity ID,
item type and name, and occurrence number within that item. Without a designer
ID it falls back to the label, item identity or message. Moving an identified
activity within a file or fixing another variable on it leaves that fingerprint
stable. Named items appear in the message. The result also preserves
`properties.itemType` and `properties.itemName` when supplied.
The [GitHub upload action](https://github.com/github/codeql-action/blob/536ab0cf61cdc964bbc218ac93b5274e7c297b2c/src/fingerprints.ts)
also computes GitHub's line fingerprint from the checkout. Each importer
applies its own matching rules.

The [fixture checks](../.github/workflows/sarif.yml) test a pair of activities
named **Check order** on lines 6 and 8, a delay on line 7, a unique label on
line 9 and an unnamed activity at file level. They check the output against
the [OASIS SARIF 2.1.0 schema](https://github.com/oasis-tcs/sarif-spec/blob/d428b42f8d4770c02cad2978d55b17252462eb2b/sarif-2.1/schema/sarif-schema-2.1.0.json)
and reject four deliberately invalid reports. On same-repository pull
requests, the workflow uploads these synthetic results to the PR ref only
after validation. It does not publish the sample alerts on the default branch.

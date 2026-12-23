# Import Workflow Analyzer findings

Generate a UTF-8 report with [`super sarif`](sarif.md) from the same commit the
receiving service will analyze. Use the same repository root for both steps so
the service can find each XAML file. Check the report for sensitive messages
and paths before sharing it. Give upload credentials only to trusted jobs.

## GitHub and Azure Pipelines

For [GitHub code scanning](https://docs.github.com/en/code-security/how-tos/find-and-fix-code-vulnerabilities/integrate-with-existing-tools/upload-sarif-file),
give the calling workflow job `contents: read` and `security-events: write`.
Private repositories also need `actions: read`. Enable GitHub Code Security
for private and internal repositories. Keep the checkout available to
`github/codeql-action/upload-sarif` so it can calculate line fingerprints.
Use one stable `category` per project. Uploading the same tool and category
twice in one workflow run fails.

For [GitHub Advanced Security for Azure DevOps](https://learn.microsoft.com/en-us/azure/devops/repos/security/github-advanced-security-code-scanning-third-party),
enable code scanning for the target repository. Give `AdvancedSecurity-Publish@1`
an absolute directory containing only that project's SARIF files in
`SarifsInputDirectory` and use a stable `Category` per project.

## SonarQube Server

Run SonarScanner CLI in the configured project. Provide a
[project analysis token](https://docs.sonarsource.com/sonarqube-server/user-guide/managing-tokens)
through the CI secret `SONAR_TOKEN`. The user who issues the token needs
**Execute Analysis** on that project.

```sh
sonar-scanner -Dsonar.sarifReportPaths=reports/orders.sarif
```

[SonarQube's SARIF importer](https://docs.sonarsource.com/sonarqube-server/analyzing-source-code/importing-external-issues/importing-issues-from-sarif-reports)
accepts comma-separated report paths and uses the first physical location
of each finding. Check the scanner logs for ignored reports. Missing driver
names, rule IDs or message text can invalidate the whole report.

Review the impact on your quality gate before importing naming or style rules.
Standard Experience treats SARIF findings as vulnerabilities and honors each
result's level. Multi-Quality Rule mode treats them as security issues and uses
the rule's default severity even when a result overrides it. External rules
stay outside SonarQube quality profiles.

## DefectDojo

Choose **SARIF** as the scan type. For automation, use an API token with
[import and reimport permission](https://docs.defectdojo.com/admin/user_management/user_permission_chart/)
on the target product or asset. Use [API v2](https://docs.defectdojo.com/automation/api/api-v2-docs/)
to send the report as `file` with `scan_type=SARIF` and the existing
`engagement` ID to `/api/v2/import-scan/`. For later scans use
`/api/v2/reimport-scan/` with the same `test` ID. Keep a separate Test for
each project and tool. DefectDojo uses the SARIF driver name to identify
the tool.

The [SARIF parser](https://docs.defectdojo.com/supported_tools/parsers/file/sarif/)
normally matches findings by title, CWE, line, file path and description.
Moving an activity can therefore create a new finding. Administrators can
enable fingerprint matching by setting `DEDUPLICATION_ALGORITHM_PER_PARSER["SARIF"]`
to `DEDUPE_ALGO_UNIQUE_ID_FROM_TOOL_OR_HASH_CODE`.

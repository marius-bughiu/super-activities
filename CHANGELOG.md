# Changelog

Each package has its own versions. See [published releases](https://github.com/marius-bughiu/super-activities/releases)
for the history of shipped packages and [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
for affected and patched versions.

## Unreleased

- **M.Super.Activities 2.0.0** will remove the Write Message sample and its designer.
  [Replace the sample](src/Super.Activities/README.md) while 1.0.1 is still installed.
  The first standalone activity must be ready before this package ships.
- **M.Super.Extensions** uses per-workflow registration. Follow the
  [upgrade instructions](README.md#how-super-finds-extensions) for custom hosts and extensions.
  SUPER-001 now requires Super Initialize first in every XAML entry point and test case.
  [Review placement](docs/robot-compatibility.md#workflow-analyzer) before publishing.
  Coded entries receive an informational SUPER-007 message.
- **M.Super.Extensions and M.Super.AppInsights.Activities** support [activity rules](docs/activity-rules.md)
  for telemetry levels, argument allow-lists, static milestones and screenshot preferences.
  Legacy attached-property APIs are obsolete. No screenshots are captured.
- **M.Super.Extensions** exposes [per-workflow job and trace identity](docs/run-context.md).
  Replace obsolete SuperRuntime calls with the activity and callback APIs. **Track Event**
  now warns through the current executor when it cannot find App Insights before initialization.
- **M.Super.AppInsights.Activities** switches to Azure Monitor OpenTelemetry. Review
  [identity and storage settings](docs/app-insights-connection.md) and
  [runtime compatibility](docs/app-insights-exporter.md) before upgrading the pair.
- Both package READMEs and release notes now point to the
  [telemetry remediation guide](docs/telemetry-remediation.md) and advisory index.
  No patched version is claimed by this unreleased entry.

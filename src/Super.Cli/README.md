![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Cli

Check UiPath XAML entry points and test cases for Super Initialize from a terminal or CI.
The `super` .NET 10 tool runs on Windows, Linux and macOS without Studio.

```sh
dotnet tool install --global M.Super.Cli
super verify ./Orders --json
super inject ./Orders --version 2.0.0 --dry-run
```

Replace the example version with the **M.Super.Extensions** version available on your
feed. Review the diff before removing `--dry-run`. Run verification again and use
UiPath's analyzer and build tools to check the edited project.
Read the [CLI guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/cli.md)
for batch operations, exit codes, settings and supported entry points.

Use `super jobs --help` to list jobs in one Orchestrator folder. Check the
[deployment and credential requirements](https://github.com/marius-bughiu/super-activities/blob/main/docs/cli.md#list-orchestrator-jobs)
before making a request. The tool bundles M.Super.Extensions.Core and M.Super.Extensions.Abstractions.

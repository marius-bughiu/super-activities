# UiPath compatibility and verification

## Choosing a project target

Keep the single `lib/net6.0` asset in the Super packages. It compiled into process packages for all three project targets below. The automated tests run CoreWF on .NET 8 and 10. Add another library target when a dependency or API requires it. Package compatibility alone cannot establish that the private workflow runtime members Super uses are available in a particular Robot build.

[Studio's Minimum Robot version](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-automation-projects) determines the **project** target for Windows and cross-platform processes. The deployed [Robot runtime](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/net-troubleshooting) can differ. The first successful Super Initialize logs a line beginning `Super attached on` with the loaded workflow assembly and informational version, .NET runtime, OS and Super build. Record the Robot product build separately.

| Minimum Robot | Project target | Cross-platform CLI pack | Windows CLI pack | In-process activity tests |
| --- | --- | --- | --- | --- |
| 22.4 | .NET 6 | Passed | Passed | Unverified |
| 24.10 | .NET 8 | Passed | Passed | Passed |
| 26.10 | .NET 10 | Passed | Passed | Passed |

On 2026-12-22 [Windows and Linux runners](https://github.com/marius-bughiu/super-activities/actions/runs/51033710165) used UiPath CLI and RPA tool 1.208.0 with local Super builds at commit `1fdb94c`. Windows projects ran through the Windows compiler. Cross-platform projects passed on Linux and on a separate macOS arm64 host. `uip rpa restore`, `analyze` and `pack` succeeded for the control and monitored workflows. The compiled package retained the direct App Insights dependency. For each target, analyzing the negative fixture reported the **SUPER-001** error against Main.xaml. The CLI returned a successful command result even for that error, so the checks read the findings. The separate `analyzer-rules list` and execution commands required sign-in on macOS.

The [in-process tests](https://github.com/marius-bughiu/super-activities/actions/runs/51033709682) ran on Windows and Linux. In a separate macOS check, six concurrent CoreWF hosts per runtime loaded Main.xaml from the packed Portable probes with a Robot API double and distinct local HTTP receivers. Each run on .NET 8.0.34 and .NET 10.0.10 produced one inventory, one runtime fingerprint and 24 completed activity events including all 20 numbered steps exactly once. These counts apply to that test host.

The CLI checks above predate the Azure Monitor migration. Its [binding experiment](app-insights-exporter.md#binding-experiment)
found a runtime conflict when the host had already loaded DiagnosticSource 6 or 8. Record the
actual assembly versions and exporter behavior on each live Robot.

For the [dispatcher provider](workflow-attachment.md), a later local check used
CLI 1.208.0 and the XAML extracted from each Portable Probe package. Six concurrent macOS
CoreWF hosts per runtime (.NET 6.0.36, 8.0.34 and 10.0.10) used a Robot API double.
Half also supplied a participant subscribed only to workflow instance events. Each reported
`path=Provider binding=initial` once and sent its one selected checkpoint, milestone and input
value to its own loopback receiver. The [automated provider tests](../tests/Super.Extensions.Tests/WorkflowProviderTests.cs)
check root entry and every activity in both host configurations.

## Live Robot matrix

Every cell below describes actual execution. **Unverified** means the test has no recorded run on that target. The CLI results above cannot fill these cells. Windows-Legacy is unsupported. Studio Web is outside the tested scope. The 22.4 minimum remains unverified on a live executor.

| Deployment and project | Robot 24.10 | Robot 2026.10 |
| --- | --- | --- |
| Studio Run and Debug, Windows | Unverified | Unverified |
| Studio Run and Debug, cross-platform | Unverified | Unverified |
| Windows attended, Windows | Unverified | Unverified |
| Windows unattended, Windows | Unverified | Unverified |
| Windows attended, cross-platform | Unverified | Unverified |
| Windows unattended, cross-platform | Unverified | Unverified |
| Linux container unattended, cross-platform | Unverified | Unverified |
| Serverless background, cross-platform | Unverified | Unverified |

Use UiPath's [workload support by OS](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/workload-support-by-operating-system) and [serverless restrictions](https://docs.uipath.com/robot/automation-cloud/latest/user-guide/frequently-asked-questions-cloud-robots-serverless) when selecting targets. Serverless infrastructure is managed. Record the actual runtime observed there and leave any version that cannot be established unverified.

## Reproduce the CLI checks

The [project compatibility workflow](https://github.com/marius-bughiu/super-activities/actions/workflows/robot-compatibility.yml) runs manually or on changes to the check. It compiles local NuGet packages, runs the CLI for Portable projects on Linux and Windows projects on Windows, and saves the command responses for 14 days. It does not publish packages or start jobs.

To reproduce locally, use the .NET 10 SDK, Node.js 24, npm and Python 3.10 or later. Run in Bash from the repository root. Use a fresh local package version and output directory for each build to avoid reusing cached packages. For Windows projects, run on Windows and change `Portable` to `Windows`.

```bash
dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
dotnet pack -c Release --no-restore -o artifacts/feed -p:MinVerVersionOverride=2.0.101
npm ci --prefix tools/robot-checks --ignore-scripts --no-audit --no-fund
export PATH="$PWD/tools/robot-checks/node_modules/.bin:$PATH"
export UIPATH_CLI_DISABLE_VERSION_SYNC=1
python3 -B -m unittest discover tools/robot-checks
python3 tools/robot-checks/check.py --feed artifacts/feed --version 2.0.101 \
  --platform Portable --output artifacts/robot --target net6.0 --target net8.0 --target net10.0
```

The generated **Control** and **Probe** have the same 20 numbered Write Line steps. Probe begins with two Super Initialize activities and has no App Insights activity. **Missing** retains the dependency but omits initialization and should produce SUPER-001 on Main.xaml. Write Line and missing Automation Hub URL warnings are expected for these synthetic workflows. Keep their CLI JSON private if it contains machine paths.

**Standalone** uses [one Track Event with a typed property](../tests/Super.AppInsights.Activities.Tests/Workflows/Child.xaml).
The test first requires SUPER-001 on Main.xaml. Only for this project's pack step it passes
`--ignored-rules SUPER-001` to CLI 1.208.0 and verifies the compiled package. This is a local
fixture with no tenant policy. In a governed project follow the organization's analyzer policy.

**Retry** depends only on M.Super.Activities. The [Robot procedure](../tools/robot-checks/retry/README.md)
checks cancellation, failures, recovery, cleanup and elapsed times. In a macOS CoreWF
host with a Robot API double, Main.xaml from each CLI 1.208.0 Portable package passed
both scopes. On .NET 6, 8 and 10 the observed waits were within 25 ms of 1, 2, 4,
8 and 10 seconds. A separate test with UiPath.System.Activities 24.10.11 and
26.10.2 preserved the original business exception on all three runtimes and stopped
after one or three attempts according to the toggle. Live execution remains unverified.

## Workflow Analyzer

When Studio loads M.Super.Extensions, **SUPER-001** checks each XAML entry point independently.
The default stays **Error** because activities executed before attachment can go unobserved.
If your policy enforces analysis before publishing, move Super Initialize before the first business
activity. Changing the severity in Workflow Analyzer changes enforcement, leaving the timing gap intact.

| Workflow root | Where to put Super Initialize |
| --- | --- |
| Sequence | First executable child, before log messages and decisions |
| Flowchart | On the start step, directly or first in that step's Sequence. Empty or disabled steps can lead there by a single outgoing edge. |
| State Machine, including REFramework | First in the initial state's Entry, before loading configuration |

Use the Super Initialize activity itself. A matching display name, an initialization inside a branch
or a [Comment Out](https://docs.uipath.com/activities/other/latest/workflow/comment-out) block,
or a disconnected flow step cannot satisfy the rule. For other root activities wrap the workflow
in a Sequence with Super Initialize first. A direct Super Initialize root also passes.

The rules use the project's relative paths for the main file, additional entry points and test cases.
They combine the Studio model with the saved [project.json](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-the-projectjson-file).
Save changes before analyzing, especially for project-wide checks. If the manifest is unavailable
only the entries exposed by the host can be checked. **SUPER-007** reports declared C# entry points
at **Info** because they have no XAML placement to check. Use `uip rpa analyze --log-level info`
to include these messages with CLI 1.208.0. This inspection does not run or instrument C# code.

The **Placement** project generated once per CLI platform uses the
[XAML fixtures](../tests/Super.Extensions.Tests/AnalyzerFixtures). Expect SUPER-001 on Late,
Branch, FlowDisconnected, MachineLate and the test case Tests/Late. First, FlowStart,
MachineEntry and the ordinary child Sub/Late should have no errors. The model tests also cover
disabled and lookalike activities without requiring an extra activity package.

Before a release, repeat the check in the target Studio version. Disable the first Super Initialize
in First.xaml and check for SUPER-001. Add an enabled copy immediately after the disabled block and
check that the error clears. Also check a coded entry point with Info messages visible. Record
the Studio build, policy and results separately from CLI runs.

## Verify execution on a licensed test Robot

1. Use a test environment with the matched Super packages available to the Robot. Open the generated projects in the indicated Studio version. Confirm the project target, package versions and the App Insights dependency after restore. Configure an isolated Application Insights resource in both Debug and Run settings. Keep argument capture off. Never commit the configured projects, credentials or raw logs.
2. Run Control and Probe in Studio Run and Debug and on the applicable attended, unattended, container or serverless host. Check the same job outcome and the same sequence of 20 checkpoints. On both Robot 24.10 and 2026.10, verify a single runtime fingerprint with `path=Provider binding=initial`, one extension inventory naming App Insights with its assembly version and SHA-256, and no attach or delivery warning. Group received events by workflow instance ID. Each numbered activity must have one Closed event. Record the full count separately to account for host wrapper activities. Save the redacted version and path line with each result. A fallback log with `path=Reflection` needs investigation. For a suspended job, verify `path=Provider binding=reload` and a fresh inventory before the first resumed step.
3. Repeat Probe with the allowed type set to a different full name. Expect an empty inventory and no Super telemetry. Restore the original setting. For Studio 2024.10, 2025.10 and 2026.10 also open Super Initialize and Track Event in a scratch sequence. Record whether the toolbox, designer and property editors render and whether settings survive save and reopen. On Super Initialize, select **Run lifecycle** and **Activity hierarchy** in **Additional events**. Verify that both selections survive reopening and that clearing them restores the default. Check that the **Event Properties** grid in Standalone shows the integer row. Where policy permits, run it without Super Initialize and verify one `Child ran` event with `ItemCount` equal to 42 and no automatic completion events.
4. For [Robot 2026.10 activity tracing](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/tracing-and-data-controls), verify the effective on state with UiPath. A platform policy can suppress tracing even if the machine override is absent. On an isolated machine where restarts are permitted, record the original system setting, set `UIPATH_DISABLE_ACTIVITY_TRACING=True` and restart the Robot Service to test the off state. Restore the original state and restart after measurement. Mark tracing unknown or unavailable on managed hosts or older builds where the switch cannot be verified.
5. For each verified tracing state, warm both workflows and alternate at least 20 paired runs on the same host. Record elapsed job time from execution start to completion including the root flush. Exclude queue time and report cold starts separately. Calculate each pair's added time as Probe minus Control. Report the median and p95 of paired differences, the median Control time, outcomes and event counts. Record any timeouts separately. No live timing data has been collected yet.

Attach a sanitized summary to [#101](https://github.com/marius-bughiu/super-activities/issues/101) before marking a cell verified. Include the date, commit, package versions, CLI, Studio and Robot builds, project target, OS, execution mode, runtime fingerprint, effective trace state, run count, outcomes, timings, event counts and any differences. Retain the source evidence with the test environment.

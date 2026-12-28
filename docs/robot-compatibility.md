# UiPath compatibility and verification

## Choosing a project target

Keep the single `lib/net6.0` target in the libraries used by workflows. It compiled into process packages for all three project targets below. The automated tests run CoreWF on .NET 8 and 10. Add another library target when a dependency or API requires it. Package compatibility alone cannot establish that the private workflow runtime members Super uses are available in a particular Robot build.

[Studio's Minimum Robot version](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-automation-projects) determines the **project** target for Windows and cross-platform processes. The deployed [Robot runtime](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/net-troubleshooting) can differ. The first successful Super Initialize logs a line beginning `Super attached on` with the loaded workflow assembly and informational version, .NET runtime, OS and Super build. Record the Robot product build separately.

| Minimum Robot | Project target | Cross-platform CLI pack | Windows CLI pack | In-process activity tests |
| --- | --- | --- | --- | --- |
| 22.4 | .NET 6 | Passed | Passed | Unverified |
| 24.10 | .NET 8 | Passed | Passed | Passed |
| 26.10 | .NET 10 | Passed | Passed | Passed |

On 2026-12-22 [Windows and Linux runners](https://github.com/marius-bughiu/super-activities/actions/runs/51033710165) used UiPath CLI and RPA tool 1.208.0 with local Super builds at commit `1fdb94c`. Windows projects ran through the Windows compiler. Cross-platform projects passed on Linux and on a separate macOS arm64 host. `uip rpa restore`, `analyze` and `pack` succeeded for the control and monitored workflows. The compiled package retained the direct App Insights dependency. For each target, analyzing the negative fixture reported the **SUPER-001** error against Main.xaml. The CLI returned a successful command result even for that error, so the checks read the findings. The separate `analyzer-rules list` and execution commands required sign-in on macOS.

The [in-process tests](https://github.com/marius-bughiu/super-activities/actions/runs/51033709682) ran on Windows and Linux. In a separate macOS check, six concurrent CoreWF hosts per runtime loaded Main.xaml from the packed Portable probes with a Robot API double and distinct local HTTP receivers. Each run on .NET 8.0.34 and .NET 10.0.10 produced one inventory, one runtime fingerprint and 24 completed activity events including all 20 numbered steps exactly once. These counts apply to that test host.

The CLI checks above predate the Abstractions package and the Azure Monitor migration.
The [binding experiment](app-insights-exporter.md#binding-experiment)
found a runtime conflict when the host had already loaded DiagnosticSource 6 or 8. Record the
actual assembly versions and exporter behavior on each live Robot. The
[OpenTelemetry exporter](opentelemetry-exporter.md#why-the-sdk-does-not-fit) loaded in the same hosts.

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

## Windows FIPS policy

These results are for machines with the [Windows FIPS policy](security/cryptography.md#windows-fips-policy) on.
Super is not FIPS validated or certified.

| Tested with the policy on | Result |
| --- | --- |
| All test suites on .NET 8 and 10, GitHub-hosted Windows | Passed on 2026-12-23 in the CI job [Windows FIPS policy](https://github.com/marius-bughiu/super-activities/actions/runs/51363335405/job/158689056428) on Windows Server 2025 (10.0.26100) with .NET 8.0.34 and 10.0.16. The check repeats for every pull request and every push to main. |
| Studio and live Robots | Unverified |

To find the result, open the newest [successful CI run on main](https://github.com/marius-bughiu/super-activities/actions/workflows/ci.yml?query=branch%3Amain+is%3Asuccess)
and select one of the two **Windows FIPS policy** jobs. Together they run every suite. The step **Print what the .NET 8 and 10 test hosts see** shows the Windows
version and the state of the policy. You can also find the jobs with the GitHub CLI. No output means that the run
is older than these checks.

```bash
repo=marius-bughiu/super-activities
run="$(gh run list -R "$repo" --workflow ci.yml --branch main --status success \
  --limit 1 --json databaseId --jq '.[0].databaseId')"
gh run view "$run" -R "$repo" --json jobs \
  --jq '.jobs[] | select(.name | startswith("Windows FIPS policy")) | {conclusion, completedAt, url}'
```

Each job builds Super, turns the policy on and stops if a new Windows PowerShell process does not see it.
Microsoft's [CNG tests for Go](https://github.com/microsoft/go-crypto-winnative/blob/main/.github/workflows/test.yml)
change the same setting on hosted runners. Then the job runs its suites in new processes. One of the
[policy tests](../tests/Super.Extensions.Core.Tests/FipsPolicyTests.cs) fails if its own process runs without
the policy. Another records that .NET itself does not report it.

A pass shows that the suites of that commit work on that Windows image while Windows reports the policy as on.
It does not show that Windows or .NET blocked an algorithm, that every algorithm is approved, or that a Robot
behaves the same way. On 2026-12-23 the hosted image was Windows Server 2025. Microsoft's
[list of validated versions](https://learn.microsoft.com/en-us/windows/security/security-foundations/certification/fips-140-validation)
did not include it.

### Repeat the test on your own machine

Use this to test another Windows version, or if hosted runners stop allowing the change. Choose a disposable
machine, because the policy affects every program on it. A domain policy can override the local setting.
Finish the [build steps](../CONTRIBUTING.md#build-and-test) first. Then run these commands in Windows
PowerShell as an administrator.

```powershell
$key = 'HKLM\SYSTEM\CurrentControlSet\Control\Lsa\FipsAlgorithmPolicy'
$before = [int](Get-ItemProperty "Registry::$key" -ErrorAction SilentlyContinue).Enabled
$env:SUPER_TEST_FIPS = '1'
try {
    reg add $key /v Enabled /t REG_DWORD /d 1 /f
    dotnet test -c Release --no-build -m:2 -p:TestTfmsInParallel=false
} finally {
    reg add $key /v Enabled /t REG_DWORD /d $before /f
    Remove-Item Env:SUPER_TEST_FIPS
}
```

## Reproduce the CLI checks

The [project compatibility workflow](https://github.com/marius-bughiu/super-activities/actions/workflows/robot-compatibility.yml)
runs on every pull request, on manual dispatch and nightly at 03:37 UTC. The hosted jobs
build local packages and run the CLI for Portable projects on Linux and Windows projects
on Windows. They retain CLI JSON for 14 days. They never publish packages or run a Robot.
The separate [licensed job](#nightly-robot-check) requires an isolated Windows host.

To reproduce locally, use the .NET 10 SDK, Node.js 24, npm and Python 3.10 or later. Run in Bash from the repository root. Use a fresh local package version and output directory for each build to avoid reusing cached packages. For Windows projects, run on Windows and change `Portable` to `Windows`.

```bash
dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
dotnet build tools/robot-checks/observer -c Release --no-restore -p:MinVerVersionOverride=2.0.101
dotnet pack -c Release --no-restore -o artifacts/feed -p:MinVerVersionOverride=2.0.101
npm ci --prefix tools/robot-checks --ignore-scripts --no-audit --no-fund
export PATH="$PWD/tools/robot-checks/node_modules/.bin:$PATH"
export UIPATH_CLI_DISABLE_VERSION_SYNC=1
python3 -B -m unittest discover tools/robot-checks
python3 tools/robot-checks/check.py --feed artifacts/feed --version 2.0.101 \
  --platform Portable --output artifacts/robot --target net6.0 --target net8.0 --target net10.0
python3 -B tools/robot-checks/inject.py --feed artifacts/feed --version 2.0.101 \
  --platform Portable --output artifacts/inject
python3 -B tools/robot-checks/rules.py --feed artifacts/feed --version 2.0.101 \
  --platform Portable --output artifacts/rules
```

Both the hosted and licensed checks inspect the CLI's `.local/AllDependencies.json`
after restore. Probe references only `M.Super.AppInsights.Activities`. It must pull in
`M.Super.Extensions`, which depends directly on `M.Super.Extensions.Core` and
`M.Super.Extensions.Abstractions`. Core depends only on Abstractions, which has no package
dependencies. Each resolved Super package must match its local
archive's version and SHA-512 hash and supply its `lib/net6.0` runtime DLL on every
target. The check requires the selected .NET framework and a matching target for each
runtime identifier in the restored project. A Windows project must resolve Windows assets.
Control restores no Super packages. Retry, Poll, Validate and Template restore only `M.Super.Activities`.
These checks establish what NuGet resolved. The licensed job separately checks
the SHA-256 hashes of the two loaded extensions in the Evidence inventory.

The [injection check](../tools/robot-checks/inject.py) compares the Core and Abstractions DLLs
bundled in the local Super CLI with the corresponding library packages byte for byte.
Injected projects reference Extensions directly and must restore both portable libraries.

**Scope** uses the same direct `M.Super.Extensions` dependency as the injected projects.
Super Initialize comes first. The outer Super Scope has a Write Line before and after a
nested Super Scope containing a Delay and a Write Line. The hosted CLI checks restore,
analyze and pack this workflow for each selected target without suppressing analyzer rules.
The licensed Robot job runs a separate set of workflows.

**Diagnostics** references only `M.Super.Diagnostics.Activities`. It requests
the lifecycle and fault events on Super Initialize, then reads and flushes
the [flight recorder](flight-recorder.md). It also includes
[Save Failure Snapshot](failure-snapshot.md), [Get Run Summary](run-summary.md) and a
[Set Capture Level](capture-level.md) scope.
The fixture itself enables no target.

**Http** (`SuperHttp{platform}{major}`) references only `M.Super.Http.Activities`.
The hosted CLI checks the bindings for [Get OAuth Token and Clear Token Cache](oauth.md)
with an empty local `SecureString` and an HTTPS token URL on `example.invalid`.
The same branch contains the four [signature activities](signing.md) and
[Send GraphQL Request](graphql.md) with a secure input and JSON output. It never runs.
CI restores, analyzes and packs this project without executing it. These checks
cannot establish Studio behavior, token exchange or GraphQL service compatibility.

**Mcp** (`SuperMcp{platform}{major}`) references only `M.Super.Mcp.Activities`. It compiles all six
[MCP activities](mcp.md) with a local and a remote server in a branch that never runs, so it starts no program
and sends no request. [What only a Robot can show](#check-the-mcp-activities) is still open.

**CodingAgents** (`SuperCodingAgents{platform}{major}`) references only `M.Super.CodingAgents.Activities`. It compiles both
[coding agent activities](coding-agents.md) with both agents in a branch that never runs, so it starts no agent.
[What only a real agent can show](#check-the-coding-agent-activities) is still open.

**Messaging** (`SuperMessaging{platform}{major}`) references the three [broker packages](messaging.md).
It compiles all six activities in each connection scope, in a branch that never runs. The restore
check compares each client library with the lock file of its package. It also requires that the restored
`librdkafka.redist` has the native Kafka library for the platform of the project. UiPath's restore names no native
file for a project, so the activity [finds it in the package folder](messaging.md#the-native-library). Whether a Robot
can load it is one of the [live checks](#verify-messaging-on-a-licensed-test-robot).

**OpenTelemetry** references only `M.Super.OpenTelemetry.Activities`. Super Initialize
requests the hierarchy and fault events. The workflow compiles the four activities for
[custom spans](custom-spans.md) and the two for [metrics](metrics.md). The CLI checks restore, analysis and packaging. The fixture sets no collector address, so the
exporter would stay dormant in a run.

**Siem** (`SuperSiem{platform}{major}`) references only `M.Super.Siem.Activities`. It requests
the lifecycle and fault events on Super Initialize and compiles
[Send Security Event, Send Splunk Event and Test Security Sink](security-events.md). The three
[Orchestrator activities](orchestrator-events.md) are in a branch that never runs. The fixture enables no
destination and contains no classified activity. The [live checks](#verify-security-events-on-a-licensed-test-robot)
have not been run.
**Coordination** references only `M.Super.Coordination.Activities`. It compiles all
[lock](coordination.md), [step](run-once.md), [rate limit and circuit activities](resilience.md) in a branch that never runs, so it needs no server. The
restore check compares the version and SHA-512 hash of `StackExchange.Redis` with the
[package lock](../src/Super.Coordination.Activities/packages.lock.json). The
[backend tests](coordination-stores.md#test-with-real-servers) use real servers without a
Robot. [What only a Robot can show](#check-the-coordination-activities) is still open.

**Banking** references only `M.Super.Banking.Activities`. It compiles all three
[bank file activities](bank-files.md) in a branch that never runs, so it writes no payment file.
The [open checks](#check-the-bank-file-activities) need Studio, a Robot and a bank.

**Data** references only `M.Super.Data.Activities`. It compiles all eleven
[data file activities](data-files.md) in a branch that never runs. The restore check compares the versions and
SHA-512 hashes of its four libraries with the [package lock](../src/Super.Data.Activities/packages.lock.json).
The [open checks](#check-the-data-file-activities) need Studio and a Robot.

**DataProtection** references only `M.Super.DataProtection.Activities`. It compiles all five
[data protection activities](data-protection.md) in a branch that never runs, so it needs no key. The
restore check fails if the package starts to need anything from Super except Abstractions.

**Edi** references only `M.Super.Edi.Activities`. It compiles all seven
[EDI activities](edi.md) with expressions that use their types, in a branch that never runs.
The [open checks](#check-the-edi-activities) need Studio, a Robot and the software of a partner.

**SecOps** references only `M.Super.SecOps.Activities`. It compiles all eight
[IOC activities](ioc-toolkit.md) and the three [certificate activities](certificates.md) with expressions that use their types, in a branch that never runs.
The open checks for [indicators](#check-the-ioc-activities) and [certificates](#check-the-certificate-activities) need Studio and a Robot.

**Testing** references only `M.Super.Testing.Activities`. It compiles all four
[testing activities](testing-activities.md) in a branch that never runs. The restore check covers Extensions and the JSON
package. UiPath.Testing.Activities is not in the closed test feed, so the [test cases](../samples/test-cases/README.md) with
Verify Expression run against a stand-in. The [open checks](#check-the-testing-activities) need Studio.

**Config** references only `M.Super.Config.Activities`. It loads a snapshot
before Super Initialize, reads two typed defaults and applies a schema.
The CLI checks both direct Super pins, YAML and schema assemblies and the
resolved Newtonsoft.Json version. In Studio, bind the protected and typed
outputs, save, reopen and run the [migration sample](../samples/reframework-config/README.md)
against two folders. Compare workflow and sink values and verify the source
names. Check failure reports and Robot logs with synthetic credentials only.
For [feature flags](feature-flags.md), drop **If Feature Enabled** into Main in each Studio version, put a step into **Then** and one into
**Else**, save and reopen. Check the list for **Value type** and the group **Super Feature Flags** in Project Settings. On a Robot, change a flag
in an asset and confirm that the next job of the same process takes the other branch. These checks are open.

**Governance** references only `M.Super.Governance.Activities`. Restore checks this package and its
Extensions, Core and Abstractions dependencies. The CLI then analyzes and packs Super Initialize followed by
[Get AI Usage Summary](ai-usage.md). The [rule check](#security-rules-in-studio) covers the security rules.

**Guardrails** references only `M.Super.Guardrails.Activities`. It compiles
[all four offline activities](guardrails.md) after Super Initialize. The restore
check compares the two parser packages with the lock file and checks that no
schema evaluator entered the graph. For desktop qualification, bind the decision
outputs, save and reopen the output policy, and run once without network access.

**Audit** references only `M.Super.Audit.Activities`. Restore checks the Audit archive
and its Extensions, Core and Abstractions dependencies before the CLI analyzes and packs
Super Initialize followed by Get Job Provenance, Write AI Audit Record and the two [evidence activities](audit-evidence.md),
which do nothing without an audit trail. For licensed execution, check
[cache location, package evidence and overhead](job-provenance.md) on both user and service accounts.

**Json** references only `M.Super.Json.Activities`. The hosted CLI restores, analyzes and
packs Validate JSON Schema with a Visual Basic object expression and a literal schema, a typed
Query JSON step and Compare JSON. The restore check compares the `Corvus.Text.Json` version and SHA-512 hash with the
[package lock](../src/Super.Json.Activities/packages.lock.json). Each target must include
that library and a compatible Newtonsoft.Json 13.x runtime assembly. No analyzer rules
are suppressed. The [workflow tests](../tests/Super.Json.Activities.Tests) cover execution in process.

**Calendar** references only `M.Super.Calendar.Activities`. The project contains the
[SLA deadline sample](../samples/sla-deadline/README.md) as a second workflow, so the CLI
analyzes and packs it as well. The restore check compares Cronos and TimeZoneConverter with the
[package lock](../src/Super.Calendar.Activities/packages.lock.json) and checks that no other
Super package entered the graph. The [workflow tests](../tests/Super.Calendar.Activities.Tests)
run the sample in process. The [live checks](#verify-the-business-calendar-on-a-licensed-test-robot)
have not been run.
### JSON live checks

These results are unverified and need a live check in Studio and on a Robot. Use synthetic files.

1. In a project with UiPath.System.Activities and UiPath.WebAPI.Activities, pass the JObject from
   **Deserialize JSON** to Query JSON. Log `GetType(Newtonsoft.Json.Linq.JToken).Assembly.Location` and the
   file version of that DLL. It should be 13.0.3 or later. Query `to_string(@)` with JMESPath. If the process
   loaded an older copy, the query must still work. Record the Studio and Robot versions.
2. Drop all nine activities in Studio. Change the type argument of Query JSON to `Int32` and to JArray.
   Drop **For Each** into Read JSON Lines and use the argument `records` as its collection. Check that the body, the
   language list and the inputs survive saving and reopening.
3. Run the [order](../samples/json-order/README.md) and [large file](../samples/json-lines/README.md) samples on
   Windows and in a cross-platform job. For a file of 1 GB, record the memory of the executor.
4. Stop a job in the middle of Read JSON Lines. No further batch may start. Test **Break** separately inside
   the scope and record what happens.

The generated **Control** and **Probe** have the same 20 numbered Write Line steps. Probe begins with two Super Initialize activities and has no App Insights activity. The first one selects **Activity hierarchy** and **Activity faults**, which App Insights needs. **Missing** retains the dependency but omits initialization and should produce SUPER-001 on Main.xaml. Write Line and missing Automation Hub URL warnings are expected for these synthetic workflows. Keep their CLI JSON private if it contains machine paths.

**Evidence** uses Probe's XAML and adds a [test observer](../tools/robot-checks/observer/Observer.cs)
as a direct dependency. Its temporary package stays in `observer-feed` under the output
directory, outside the shipping feed. It receives workflow events through the same
discovery mechanism as App Insights and logs only the step number and state. No
application arguments or connection strings are required. Expect the unconfigured
App Insights extension to warn once and remain dormant. The optional observer changes
the measurement overhead, so use the original Probe for timing comparisons.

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

**Poll** depends only on M.Super.Activities. The [Robot procedure](../tools/robot-checks/poll/README.md)
checks the typed value, attempts, elapsed times, timeout error and a graceful stop.
It also lists the Studio steps for a generic activity. The
[workflow tests](../tests/Super.Activities.Tests/PollWorkflowTests.cs) run the same XAML
files and the [file](../samples/poll-file/README.md) and [job](../samples/poll-api-job/README.md)
samples in process with simulated time. The job sample runs with a stand-in for UiPath's
HTTP Request. Outside CI it also ran in a macOS CoreWF host on .NET 8 with the real
activity from UiPath.WebAPI.Activities.Runtime 2.5.3, a local endpoint and placeholders for
three other UiPath assemblies. The wait continued after refused, interrupted and slow
requests. Studio's handling of the generic activity and live execution remain unverified.
The nightly Robot check leaves Poll out.

**Validate** depends only on M.Super.Activities. The [Robot procedure](../tools/robot-checks/validate/README.md)
checks both validation activities and shows which exception type a project raises. The
[workflow tests](../tests/Super.Activities.Tests/ValidationWorkflowTests.cs) run the same XAML
file and the [REFramework sample](../samples/reframework-validation/README.md) in process.
They use a [stand-in](../tests/Super.UiPathStandIn) for UiPath's exception. The
[exception tests](../tests/Super.Activities.Tests/ValidationFailureTests.cs) also run without
it. On 2026-12-23 they passed outside CI with the real `UiPath.System.Activities.dll`. The
Portable and Windows files of the runtime packages 24.10.11 and 26.12.0 each raised
`UiPath.Core.BusinessRuleException` in a macOS CoreWF host on .NET 8 and 10. The Portable
files and the other validation tests also passed on .NET 6. To repeat the exception tests
with an installed version, run

```sh
SUPER_ACTIVITIES_UIPATH=/path/to/UiPath.System.Activities.dll \
  dotnet test tests/Super.Activities.Tests -c Release --filter FullyQualifiedName~ValidationFailureTests
```

The following results are still missing. They are tracked in
[#101](https://github.com/marius-bughiu/super-activities/issues/101). The nightly Robot check
leaves Validate out.

| Needs a live check | Result |
| --- | --- |
| Rules table in Studio 2024.10, 2025.10 and 2026.10 | Unverified |
| Validation workflow on a Robot, with and without `UiPath.System.Activities` | Unverified |
| Invalid queue item in a REFramework process is a business exception and is not retried | Unverified |

**Template** depends only on M.Super.Activities. The [Robot procedure](../tools/robot-checks/template/README.md)
renders a data table, checks an incomplete template and refuses a file outside of the project. The
[workflow tests](../tests/Super.Activities.Tests/TemplateWorkflowTests.cs) run the same XAML file and the
[HTML report](../samples/html-report/README.md) in process. The nightly Robot check leaves Template out.

| Needs a live check | Result |
| --- | --- |
| Template text with several lines in Studio 2024.10, 2025.10 and 2026.10 | Unverified |
| Template checks on a Windows and a cross-platform Robot with the same output | Unverified |
| HTML report of a published process that reads its template files | Unverified |

## Nightly Robot check

The public repository currently has no licensed runner. A skipped **Licensed Windows
Robot** job leaves live compatibility unverified. Run [the manual protocol](#verify-execution-on-a-licensed-test-robot)
for each release candidate until repeated nightly runs on the target Robot line are available.

1. Use a private test mirror containing only trusted, reviewed revisions. Sync the
   exact commit under test to its default branch. Keep the runner inaccessible to
   forks and untrusted contributors. Follow [GitHub's guidance on private and ephemeral
   runners](https://docs.github.com/en/actions/reference/security/secure-use#hardening-for-self-hosted-runners).
   Avoid attaching a machine with a Robot session to this public repository.
2. Provide an isolated Windows x64 test image with a licensed local Robot and Studio,
   an interactive test user signed into UiPath, PowerShell 7.4+, Git, Python 3.10+,
   Node.js 24 and the .NET 10 SDK. Use a fresh session with no other jobs or projects.
   Register the runner in the trusted mirror only with labels `self-hosted`, `Windows`,
   `X64` and `uipath-robot`. Retire the image after the run. Keep secrets and customer
   projects off it.
3. Set the private repository variable `SUPER_ROBOT_NIGHTLY` to `true`. Choose
   `SUPER_ROBOT_TARGET` from the target table, for example `net8.0` (default) or
   `net10.0`. Set `SUPER_ROBOT_BUILD` to the dotted product build on the image.
   It appears as a declared value and defaults to `unknown`. Use a separate run
   per Robot line. Never infer the installed Robot version from the project target.
4. Dispatch **UiPath project compatibility** on the default branch. The scheduled job
   uses the same path. It waits for the hosted CLI jobs, rebuilds the exact revision,
   restores fresh projects and runs Control, Evidence and Retry locally in both Windows
   and Portable projects. Only schedule and manual events in the private mirror can
   select this runner. The job deliberately omits remote execution and publication.

The workflow installs both CLI packages from [the npm lock](../tools/robot-checks/package-lock.json)
with scripts disabled and version sync off. The pinned CLI 1.208.0 and RPA tool
are available on the public npm registry. The [run command](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-rpa-run-debug)
can use different execution backends. Record the observed backend and Studio version
separately. The installed `uip rpa run --help` uses `--execution-log-level Trace` for
workflow output. The general `--log-level` controls CLI diagnostics.

For a local rehearsal on that Windows image, build the packages and observer and
install the CLI as in the reproduction steps. Use a fresh feed version and result path.

```powershell
$env:PATH = "$(Resolve-Path tools/robot-checks/node_modules/.bin);$env:PATH"
python -B tools/robot-checks/nightly.py --version 2.0.101 --feed artifacts/feed --target net8.0 --report artifacts/robot-result.json
```

### Reading the evidence

Download `robot-execution` within 14 days. The [runner](../tools/robot-checks/nightly.py)
captures the command streams in memory and saves only the verified fields in
`robot-result.json`. All six cases must pass on the same commit. A CLI failure,
missing or malformed evidence, mismatched DLL or timeout fails the job. A timeout
also stops subsequent launches. Check the test machine privately for an unfinished
job before retrying. Keep raw logs, authentication details and local paths out of issues.

| Case | Required observations |
| --- | --- |
| Control | Successful completion and 20 checkpoints in order, without Super callbacks. |
| Evidence | The same checkpoints, exactly one provider startup line with the extension inventory, both DLL hashes matching the build, then one Executing and Closed pair per numbered step in order. |
| Retry | Six attempts in the recovery scope, all six expected warnings across both scopes and a successful final Try Catch check. |

`commandElapsedMs` includes CLI and startup overhead. Use the paired-run protocol below
for performance results. A successful local CLI run establishes only that run's behavior.
Keep Debug, unattended, cloud, Orchestrator stop, tracing modes and actual Azure ingestion
as distinct checks. Locally, the verifier matched the inventory and 40 events from
CoreWF on .NET 6, 8 and 10 with a Robot API double and a simulated CLI envelope.
The available macOS CLI required sign-in for execution. No entry in the live matrix
has been changed on that basis.

## Workflow Analyzer

See [rules and governance](governance.md) for SUPER-001 to SUPER-009 and
their defaults. The [CLI tests](../tools/robot-checks/inject.py) run
the sample policy with `--stop-on-rule-violation`. They require exit 1 for
a missing dependency or missing initializer and exit 0 for a clean project
and one with SUPER-002, SUPER-004 and SUPER-009 advisories.
The [Studio publish check](governance.md#verify-the-publish-gate-in-studio)
requires a separate deployment of the policy.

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

One [Load Configuration](configuration-activities.md) may run immediately
before Super Initialize in the same entry Sequence, including inside the
starting FlowStep or initial state's Entry. No other setup activity may intervene.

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

### Security rules in Studio

The [rule check](../tools/robot-checks/rules.py) runs in CI and creates a Visual Basic and a C# project from
[these workflows](../tools/robot-checks/rules). They use UiPath.System.Activities 26.10.2,
UiPath.WebAPI.Activities 2.5.3 and UiPath.Database.Activities 3.1.0. An activity whose name starts with a
[rule ID](security-rules.md) must be reported by that rule, and no other activity may be.

The policies turn SUPER-001 to SUPER-009 off, because the workflows have no Super Initialize. These rules come with
the dependency on `M.Super.Extensions`.

- With the sample policy, the CLI must exit 0 and list each finding with its level, file and activity.
- With every rule at Error, one approved host and suppressions for all activities but one, it must exit 1
  with exactly that finding, an unapproved feed (SUPER-SUP-001) and the prerelease build of the package itself (SUPER-SUP-002).
- No response may contain the synthetic credentials.

Portable projects have no **Private** option, no Invoke PowerShell and no Multiple Assign. The checks for these
run on Windows only.

**State on 2026-12-26:** passed for both languages on Windows and Linux in
[this run](https://github.com/marius-bughiu/super-activities/actions/runs/51988560308). UiPath does not document how the
analyzer names the fields of **Assign** and the rows of **Multiple Assign**. The run shows that the rules can read both.
An earlier run showed that the model has no text for the condition of a loop. For the cross-platform projects on Linux it had no
annotations either. The rules [read both from the saved file](security-rules.md#limits), and this run covers that too.
SUPER-AI-004 and SUPER-AI-005 need other packages, so the CLI check does not cover them. They are tested with a model of the workflow only.
The check does not call `uip rpa analyzer-rules list`, so we do not know yet whether that command lists the rules of a package.

Studio itself is not covered. Before a release, run the check on Windows and open the projects in `artifacts/rules`
with the local feed enabled. For the last three rows use a test policy.

| Check | Studio 2024.10 | Studio 2025.10 | Studio 2026.10 |
| --- | --- | --- | --- |
| **Workflow Analyzer Settings** lists all SUPER-SEC and SUPER-SUP rules with their parameters | Unverified | Unverified | Unverified |
| **Workflow Analyzer Settings** lists SUPER-AI-003 to SUPER-AI-007, and `AllowedMcpServers` keeps JSON text after a restart | Unverified | Unverified | Unverified |
| SUPER-AI-004 reports a mail and a page of **Use Application/Browser** in a prompt, and SUPER-AI-005 an **MCP Client Scope** with `npx` and no version | Unverified | Unverified | Unverified |
| With `ApprovedFeeds` and `ProductionProjects` set, SUPER-SUP-001 and SUPER-SUP-002 report the feed and the prerelease package | Unverified | Unverified | Unverified |
| **Analyze Project** reports the marked activities, and a click on a finding opens the activity | Unverified | Unverified | Unverified |
| A changed parameter and a suppression take effect and survive a restart | Unverified | Unverified | Unverified |
| `UiPath.Studio.CommandLine.exe analyze` prints the same findings | Unverified | Unverified | Unverified |
| The project publishes, although no workflow uses the package | Unverified | Unverified | Unverified |
| The rules load from a package that the policy deploys | Unverified | Unverified | Unverified |
| The rules load from the **Workflow Analyzer Rules Location** | Unverified | Unverified | Unverified |
| Automation Ops sets severity, parameters and suppressions, and an Error [blocks publishing](governance.md#verify-the-publish-gate-in-studio) | Unverified | Unverified | Unverified |

Repeat the first three rows in a Studio that does not use English. The rules know the English labels only.

## Dependency audit

Tests of [`super deps audit`](dependency-audit.md) use local feeds, recorded answers and certificates that they create. CI runs them
on Windows and Linux. These checks need a system that CI does not have.

| Check | State |
| --- | --- |
| On Windows, a UiPath package with an author signature and a nuget.org package pass with `signatureValidationMode` set to `require` and the owners in `trustedSigners` | Unverified |
| The same `NuGet.config` in the [Robot folder](https://docs.uipath.com/robot/standalone/latest/admin-guide/package-signature-verification) makes the Robot refuse the packages that the audit reports as unsigned or untrusted | Unverified |
| On Windows with the network disconnected, `--offline` finishes and a firewall log shows no attempt to connect. Certificate checks of Windows belong to this | Unverified |
| `--feed` reads the tenant feed and a folder feed of Orchestrator with credentials from the configuration | Unverified |
| Studio and the Robot take a package only from the feed that `packageSourceMapping` names | Unverified |
| The packages in the local folder of Studio have the same content as those on the Official feed, so they cause no `dependency-confusion` | Unverified |
| On Windows, a changed package in a project ends the audit with exit code 2, and the message names the package | Covered by a test that has not run on Windows yet |
| GitHub code scanning accepts an uploaded report, shows the line in `project.json` and closes an accepted finding | Unverified |

On macOS, NuGet and the audit both refuse the old timestamp certificates of some packages. Use Windows or Linux for the first row.

## Job traces

Tests of [`super trace` and `super mcp`](trace-command.md) use synthetic answers in the documented formats and the official MCP client.
These checks need an account, a server or Windows. Use a test job with synthetic data.

| Check | State |
| --- | --- |
| A failed job on a licensed Robot with App Insights: `super trace failure` with `appinsights` and with `loganalytics` names the exception and the activity | Unverified |
| A job whose isolated workflow fails while the caller handles it, with and without a [trace context](trace-context.md): the outcome is that of the caller or `Unknown`, and never `Faulted` | Unverified |
| On Windows, `super trace get --json > file` in Command Prompt and Windows PowerShell keeps names such as `Prüfe Rechnung 請求` after parsing | Unverified |
| Sign-in with a service principal, a workload identity, a managed identity and `az login`, each with **Reader** on the one resource. Without the role the message asks for it | Unverified |
| A job with more than 20,000 records ends within the time limit of the service and reports the rest as left out | Unverified |
| The same failed job over OTLP in Grafana Tempo 3.1 and Jaeger 2.23 and 2.18, by trace ID and, with a caller's trace, by the job key attribute. Repeat with a Tempo tenant | Unverified |
| A failure snapshot of a licensed Robot, in the entry workflow and in an invoked file: it has the IdRef after publishing, and with `--project` the location is `confirmed` and right | Unverified |
| `uip rpa debug start` stops at the `breakpoint` that the command prints. Repeat with a file in a subfolder and an IdRef with a backtick | Unverified |
| Claude Code and Codex list the three tools with the configurations of the guide and answer a question about a failed job | Unverified |
| `uip traces spans get --job-key` for a Robot 2026.10 job with activity tracing: does it return the activities | Unverified |

## Agent documentation

Tests of [`super deps agent-docs`](agent-docs.md) use packages and skills that they create. Record the Studio build, the versions of the packages
and the `super` version with each result.

| Check | State |
| --- | --- |
| In Studio 2026.10, a project with a UiPath package, a Super package and a package with an own dependency has the same files in `.local/docs/packages/<PackageId>/` as the `sources` of the JSON report. Compare names and SHA-256 | Unverified |
| The same project shows whether Studio copies the files of indirect dependencies. If not, mark or leave them out in the report | Unverified |
| A package with a nested folder, a script, a file of 5 MiB, a name with a blank and a file in `contentFiles/any/any/docs/` shows what Studio copies "as-is" | Unverified |
| After an update of one package, `.local/docs` has the files that `--diff` names and no file of the old version, and `.local/docs/manifest.json` has the new version | Unverified |
| `uip skills install` writes to the folders in the [table](agent-docs.md#skills) for each agent, and the report lists every installed skill. Repeat it with `--repo` and a test repository | Unverified |
| GitHub code scanning accepts an uploaded report and shows a finding in a skill at its file and line | Unverified |
| Claude Code and Codex list the three [Super skills](agent-skills.md) after installation. Without a trusted CLI, the Orders preview reports the existing pin and placement without edits or a verification claim. With `super-adopt`, each of them changes a sample project until `super verify` ends with 0, asks before the change and leaves the commit to the user | Unverified |
| `uip skills install --repo` with a checkout of this repository installs the Super skills for Claude Code and Codex. Record whether it needs the root or the folder `skills` | Unverified |
| The [manual debugger handoff](trace-command.md#continue-in-the-debugger) runs the version in the Git worktree, also after the UiPath CLI has opened the project of the current branch. Both copies have the same project ID, and UiPath [saw its headless Studio mix the files of two such projects](https://github.com/UiPath/skills/blob/cd01d875673912f1dbb777f7de4d1209096d5f6f/skills/uipath-activity-migrator/references/runtime-verification-guide.md) | Unverified |

## Verify execution on a licensed test Robot

For the numbered checkpoint comparison, set **Super Extensions → Volume policy** to
`{"successPercent":100,"exclude":[]}` in both execution modes. Record the policy with
the results. The [default selection](volume-control.md) can omit healthy steps even when
all callbacks fired.

1. Use a test environment with the matched Super packages available to the Robot. Open the generated projects in the indicated Studio version. Confirm the project target, package versions and the App Insights dependency after restore. Configure an isolated Application Insights resource in both Debug and Run settings. Keep argument capture off. Never commit the configured projects, credentials or raw logs.
2. Run Control and Probe in Studio Run and Debug and on the applicable attended, unattended, container or serverless host. Check the same job outcome and the same sequence of 20 checkpoints. On both Robot 24.10 and 2026.10, verify a single [startup line](diagnostics.md) with `path=Provider binding=initial status=Attached`, `AppInsights` in `sinks` and its assembly version and SHA-256 in `extension inventory`. Check `Super run summary` for drops, failures and pending events. Expect no attach or delivery warning. Leave **Legacy events** off. Each job must have one row in `requests` with `resultCode` equal to `Closed`. Group the rows in `dependencies` by `operation_Id` and `name`. Each of the 20 activities from `Reference step 1` to `Reference step 20` must have one row with `resultCode` equal to `Closed`. Expect no rows in `customEvents`. Record the full count separately to account for host wrapper activities. Save the redacted version and path line with each result. A fallback log with `path=Reflection` needs investigation. For a suspended job, verify `path=Provider binding=reload` and a fresh inventory before the first resumed step. Expect one request with `resultCode` equal to `Unfinished` for the part before the suspension and another one for the rest.
3. Repeat Probe with the allowed type set to a different full name. Expect an empty inventory and no Super telemetry. Restore the original setting. For Studio 2024.10, 2025.10 and 2026.10 also open Super Initialize, Check Super Connections, Get Super Status and Track Event in a scratch sequence. Bind **Status** to a `Super.Extensions.SuperStatus` variable and check `Attach.State` after initialization. Record whether the toolbox, designer and property editors render and whether settings survive save and reopen. On Super Initialize, select **Run lifecycle** and **Activity hierarchy** in **Additional events**. Verify that both selections survive reopening and that clearing them restores the default. Check that the **Event Properties** grid in Standalone shows the integer row. Where policy permits, run it without Super Initialize and verify one `Child ran` event with `ItemCount` equal to 42 and no automatic completion events.
4. For [Robot 2026.10 activity tracing](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/tracing-and-data-controls), verify the effective on state with UiPath. A platform policy can suppress tracing even if the machine override is absent. On an isolated machine where restarts are permitted, record the original system setting, set `UIPATH_DISABLE_ACTIVITY_TRACING=True` and restart the Robot Service to test the off state. Restore the original state and restart after measurement. Mark tracing unknown or unavailable on managed hosts or older builds where the switch cannot be verified.
5. For each verified tracing state, warm both workflows and alternate at least 20 paired runs on the same host. Record elapsed job time from execution start to completion including the root flush. Exclude queue time and report cold starts separately. Calculate each pair's added time as Probe minus Control. Report the median and p95 of paired differences, the median Control time, outcomes and event counts. Record any timeouts separately. No live timing data has been collected yet.

Attach a sanitized summary to [#101](https://github.com/marius-bughiu/super-activities/issues/101) before marking a cell verified. Include the date, commit, package versions, CLI, Studio and Robot builds, project target, OS, execution mode, runtime fingerprint, effective trace state, run count, outcomes, timings, event counts and any differences. Retain the source evidence with the test environment.

## Check the bank file activities

The [tests](../tests/Super.Banking.Activities.Tests) run every activity, the [sample](../samples/bank-statement/README.md)
and the examples of the reference with invented files. None of the following checks has been done. Attach the
Studio and Robot versions with the result to [#101](https://github.com/marius-bughiu/super-activities/issues/101), but never
a file or a number of a real account.

1. **Official schemas.** Download pain.001.001.03.xsd and pain.001.001.09.xsd from [ISO 20022](https://www.iso20022.org/iso-20022-message-definitions)
   and accept its terms yourself. Put them into one folder, set `SUPER_BANKING_SCHEMAS` to it and run the test
   `MatchesTheOfficialSchemas`. Without the variable that test is skipped.
2. **A bank.** Upload a payment file of each version to the test portal of a bank. Read its pain.002 answer.
3. **Real statements.** Read statements of at least two banks in each format on a machine that may hold them.
   Record the bank, the format and each error text, which has no value of the file.
4. **Studio.** Check the icons, tooltips and required fields of the three activities and the list **Message version**.
   Leave **Expected count** and **Expected total** empty once and set them once. Save, close and reopen the workflow.
5. **Windows and Linux Robot.** Run the sample with both statements as an unattended job on both systems.

## Check the data file activities

The [tests](../tests/Super.Data.Activities.Tests) run every activity, the [sample](../samples/data-files/README.md) and the
examples of the reference in Visual Basic and C#. They exchange files with Apache Arrow and the Apache Avro
library. None of the following checks has been done. Attach the Studio and Robot versions with the result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Studio.** Check the icons, tooltips and required fields of all eleven activities and both **Compression** lists.
   Drop two activities into **For Each Data Batch** and use `batch.Rows.Count`. Create a variable for **Table** and one
   for **Result** of Read YAML from the property. Save, close and reopen the workflow. Repeat it in a C# project.
2. **Windows and Linux Robot.** Run the sample as an unattended job on both, in projects with Minimum Robot version
   22.4 and 24.10. On Linux use a Robot container without extra system packages. Confirm that the total is 3250.50.
   The .NET 6 project also shows whether the Robot loads the copy of System.Runtime.CompilerServices.Unsafe that Snappier
   brings.
3. **Large file.** Create a Parquet file of at least 5 GB with the [test command](data-files.md#large-files) and `SUPER_DATA_FILE`, or
   with another program. Copy it to the Robot. Read it with **For Each Data Batch** and record the working set of the
   executor every minute. It must stay level after the first batches.
   Stop the job in the middle and check that it ends.
4. **Break.** Use UiPath's **Break** in the body and record what happens.
5. **Other programs.** Write the types of the [type table](data-files.md#types) with **Write Parquet** and **Write Avro**. Open the files
   in Spark or Databricks, Snowflake, BigQuery and DuckDB. Compare decimals, times, UUIDs and missing values.
   Export one table with each compression from there and read it back.
6. **Network share.** Write a file to an SMB share while another robot has the old file open. The activity must
   fail and leave the old file unchanged.

## Check the EDI activities

The [tests](../tests/Super.Edi.Activities.Tests) run every activity and the
[sample](../samples/edi-orders/README.md) in a test host. None of the following checks has been done.
Attach the Studio and Robot versions with the result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Studio.** Check the icons, tooltips and required fields of all seven activities and the lists **Split by** and **Type**.
   Create a variable for **Tables** from the property and use `Tables("Orders")` in **For Each Row**. Save, close and reopen the workflow.
2. **Robot.** Run the sample as an unattended job on Windows and Linux and compare the summary with the README.
3. **Large file.** Split a file of at least 1 GB by group into a folder. Record the working set of the executor every minute. It
   must stay level. Stop the job in the middle and check that no parts are left.
4. **Partner software.** Read files from **Build X12** and **Build EDIFACT** and a 997, 999 and CONTRL with the EDI software of a partner or
   with a validator. Include one rejected transaction and one group with a wrong count. Read files of that software with the parse activities.

## Check the IOC activities

The [tests](../tests/Super.SecOps.Activities.Tests) run every activity and the
[sample](../samples/ioc-report/README.md) in a test host. None of the following checks has been done.
Attach the Studio and Robot versions with the result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Studio.** Check the icons, tooltips and required fields of the eight IOC activities and the **TLP label** list.
   Create a variable for **Indicators** from the property. It must have the type
   `Super.SecOps.Activities.Indicator[]`. Use it in **For Each** and read `item.Normalized`. Save, close
   and reopen the workflow.
2. **Robot without a network.** Run the sample on a Windows and on a Linux Robot whose network is off after the
   job has started. Compare the summary with the README.
3. **Languages.** Run the sample on Windows with the display languages Turkish and Japanese. The result must be the
   same. The [tests](../tests/Super.SecOps.Activities.Tests/ExtractionTests.cs) switch the culture of one process only.
4. **Threat platform.** Import a bundle from **Build STIX Bundle** into test instances of MISP, OpenCTI and Microsoft
   Sentinel. Check the values, the validity and the TLP 2.0 label. Import it twice and note which objects are
   duplicated. Export a bundle from each and read it with **Parse STIX Bundle**.

## Check the certificate activities

The [tests](../tests/Super.SecOps.Activities.Tests/Certificates) use TLS servers on the same machine and certificates that they
create. None of the following checks has been done. Attach the Studio and Robot versions with the result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Studio.** Check the icons, tooltips and required fields of the three activities and the **Location** list. Create a
   variable for **Certificate** from the property. Add it to a `List(Of Super.SecOps.Activities.CertificateInfo)` in a
   loop and give the list to **Check Certificate Expiry**. Save, close and reopen the workflow.
2. **Servers.** On a Windows and on a Linux Robot, check a public server, a server with an internal root, and test servers with
   an expired certificate, a wrong name, a self-signed certificate and a missing intermediate. Compare **Problems** on both
   systems.
3. **Other TLS software.** Check IIS, nginx, a load balancer and an LDAPS port. Check a server that requires a client
   certificate and one that offers only TLS 1.0. Record the result or the error message.
4. **Windows stores.** List `My` of the machine and of the user as an ordinary Robot account and compare the list with
   `certlm.msc` and `certmgr.msc`. Repeat with a store that this account cannot read.
5. **.NET 6.** On a Robot with .NET 6, check a test server without its intermediate certificate and record whether the
   Robot opens the issuer address of the certificate. Renew the certificate and check whether the next run returns the new one.
6. **New Windows machine.** Check a public server whose root is not in the store `Root` of the machine yet and record **Problems**.
   Install the root and check again.

## Check the testing activities

The [tests](../tests/Super.Testing.Activities.Tests) run every activity and the
[test cases](../samples/test-cases/README.md) in a workflow host with a Robot API double and a stand-in for UiPath's Verify
Expression. **Every check below is unverified.** Attach the Studio and Robot versions with the result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Studio.** In 2024.10, 2025.10 and 2026.10 check the icons, tooltips and required fields of all four activities, the
   lists **Check** and **Match by** and the note on Inject Fault. Find **Test profile** under Super Extensions and both
   settings under Super Testing. Save, close and reopen a workflow with each activity.
2. **UiPath's activities.** Run the three test cases with the current UiPath.Testing.Activities on a Windows and on a
   cross-platform project. Check the **Verify Expression** results and their messages in Test Explorer.
3. **Test Manager.** Run the test cases as a test set from Orchestrator with Test Manager connected. Record which messages arrive. The
   package itself reports nothing.
4. **Who started the run.** Record `InitiatedBy` for Run and Debug in Studio, Test Explorer, an Orchestrator test set, a normal job,
   the Assistant and the command line. **Update snapshots** must write files only for the first three.
   If Test Explorer reports another value, the update is refused with `SUPER-D024`.
5. **Run and Debug values.** Give **Test profile** different Run and Debug values. Record which one a test case, a debug run and
   a published process use. The warning `SUPER-D023` shows the result.
6. **Published process.** Publish a project with the test profile and the update mode on. Run it as an unattended job. Expect
   `SUPER-D023` with "not started by Studio", a refused update and no changed file. Then set
   `Super.Extensions.TestProfile` to `false` in the [machine file](machine-configuration.md) and expect no fault.
7. **Golden files.** Check that a test case that Orchestrator starts finds the files in `Snapshots` of the published package.
8. **Recording.** Compare **Check Activity Runs** for a step in the main file and for one in a file called with **Invoke Workflow
   File**, isolated and not isolated. Record whether the second one is in the recording and whether the host keeps designer IDs.

## Check the coordination activities

The [backend tests](../tests/Super.Coordination.Activities.Tests/BackendTests.cs) let several
processes compete on one build machine. None of the following checks has been done. Use a
test server and the [sample](../samples/coordination/README.md). Attach the Robot, Studio, server
and driver versions with a sanitized result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Two machines.** Run `PostInvoices.xaml` on one machine and `CloseMonth.xaml` on another at
   the same time, with SQL Server and with Redis. Compare the job logs. The ledger steps must
   never overlap.
2. **Crash.** End the executor process of the job that holds the ledger and measure how long
   the other job waits. Repeat with an unplugged network cable. Compare both times with the
   [documented ones](coordination.md#a-crash-keeps-the-resource-busy-for-a-while).
3. **Single instance.** Start `PostInvoices.xaml` twice. The second job must be Successful and
   its log must show one line about the skipped body. Check that the Robot reports the process
   name for attended, unattended and debug runs.
4. **Stop and Kill.** Use both in Orchestrator on a job that waits and on one that holds a lock.
   After Kill the lock must be free. Note whether the scope released it before the process ended.
5. **Suspension.** Put **Wait for Form Task and Resume** into a Lock Scope. Check the error in
   Studio, in the CLI and at the start of the job. Only the [metadata of this activity](coordination-stores.md#reject-activities-that-suspend-the-job)
   has been checked so far. Repeat with **Run Job** in each execution mode, with the activity in
   an invoked file and between Acquire Lock and Release Lock. No job may stay in the Running state.
6. **Forgotten lock.** Remove Release Lock from `CloseMonth.xaml`. The lock must be free after the
   job ends. Repeat with the original file and an error that nothing catches. Then take the lock
   in a file that you call with **Invoke Workflow File** and return the handle, with and without
   **Isolated**. Note when the lock ends and which error appears.
7. **SQL Server driver.** Run a .NET 6 project with driver 5.2 and a .NET 8 project with 6.1, with
   and without `UiPath.Database.Activities`. Start without it on Windows, because its activities also help
   .NET to [find the native library](coordination.md#sql-server) of the driver. Remove unused packages in Studio
   and check whether the driver stays.
8. **Studio.** Check icons, tooltips, lists and required fields of all thirteen activities. Create the
   variable for **Handle** from the property. Save, close and reopen the workflow.
9. **Other servers.** Repeat the first two checks with SQL Server on another machine, Azure SQL
   Database, a hosted Redis and a real Azure Storage account. Include a failover of the first three.
   Repeat them with PostgreSQL on another machine, with Npgsql 8.0 in a .NET 6 project and with PgBouncer
   in transaction mode.
10. **Run Once.** Run `PostQueueItem.xaml` for one queue item on two machines at the same time, with SQL
    Server, PostgreSQL and Redis. One job posts and the other skips. End the executor process during
    the posting and measure when a waiting job takes over.
11. **Queue retry.** Let the confirmation in `PostQueueItem.xaml` fail and let Orchestrator retry the item.
    Check that the new item has the same reference and that only the confirmation runs. Note `ItemKey` of
    both items and compare it with `Key` and `UniqueKey` in the API.
12. **Job ID.** Use **Key scope** Job. Note whether the ID stays the same after a suspension and resume and
    whether it changes after a restart. Check that a debug run in Studio reports an ID.
13. **Rate limit.** Run `CallApi.xaml` in a loop on three robots for five minutes, with a limit of 10 per minute and
    each supported server. Count `API called` in the job logs. No more than 60 calls may start. Use **Kill** on a
    waiting job and check that the others keep their start times.
14. **Circuit.** Let the call in `CallApi.xaml` fail on three robots until one of them logs `opened circuit`. The
    others must stop calling at once, also those that wait for a permit. After the break exactly one logs
    `tests circuit`. End its executor process and measure when the next one tests. Let that one succeed and check that
    all robots call again. Repeat with the Rate Limit Scope in an invoked file and note whether a waiting job still
    finds the open circuit.
15. **State of one job.** Set **Shared by** to This job and leave the connection string empty. Check that two jobs on
    one robot do not share the limit. Repeat with a job that runs directly after another one, and with preloaded
    execution.
16. **HTTP Request.** Send a request that returns 503 and one that times out inside a Circuit Breaker Scope, with
    **Continue on error** False and no retry policy. Note which ones throw and which exception types appear.

## Check the MCP activities

The [tests](../tests/Super.Mcp.Activities.Tests) run whole workflows against a server built with the official SDK, in a
.NET test host on Windows and Linux. None of the following checks has been done. Use synthetic data and attach the
Robot, Studio and server versions with a sanitized result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Local server.** Run the [sample](../samples/mcp-client/README.md) on a Robot with a standalone Orchestrator, in a
   Windows and in a cross-platform project, with Robot 24.10 and 2026.10. Expect `Echo: ` and the text. This also
   shows whether `npx.cmd` starts from the `PATH` of a service-mode Robot.
2. **Remote server.** Call a tool of a Streamable HTTP server behind the company proxy, once with a bearer token
   and once with client credentials from a Credential asset.
3. **Allow-list.** Remove the tool from the setting. Expect `McpNotAllowedException`, one `blocked` record and no
   request in the log of the server. Set the list through an asset too.
4. **End of the server.** Note the process IDs of a server that starts a second program. Both must be gone after
   the scope, after a failed body, after **Stop** with a body that reacts to **Should Stop** and after **Kill**.
   Repeat in a Linux container. Look for the server after ending the executor process itself.
5. **Records.** Compare the audit records of these runs with the calls. Expect one for each and no arguments in it or in
   the Robot log at level Information.
6. **Studio.** In 2024.10, 2025.10 and 2026.10 check icons, tooltips, both dictionary editors and the list for
   **Arguments** of all six activities. Save and reopen. Check the project setting and its error for invalid JSON.

## Check the signature activities

The [tests](../tests/Super.Http.Activities.Tests) run in a normal .NET process with published examples, a local HTTPS server
and synthetic keys. None of the following checks has been done. Attach the Robot, Studio and package versions with a
sanitized result to [#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **AWS.** Give a test identity one read permission. Sign a request with **Sign AWS Request**, pass **Signed headers** to
   HTTP Request and expect status 200. Repeat with a `POST` body, a session token, a path with a space and an object in S3.
   Write a slash of the object key as `/` and as `%2F`.
   If you use OpenSearch Serverless or VPC Lattice, repeat with a `POST` body there too.
   Note whether HTTP Request changes a signed header, the address or the body.
2. **Key set.** Validate a token of a test tenant with its `jwks_uri` through the company proxy. Expect one download for
   several tokens. Change the audience and expect an error.
3. **Token.** Send a token of **Create JWT** to a test API that knows the public key. Use a PFX file and a certificate from
   the Windows store.
4. **Webhooks.** Store a real delivery of each sender that you use, with its headers and the exact body, and verify it. Repeat with
   the wrong secret. For Integration Service, check whether the trigger keeps the original body.
5. **Studio.** In 2024.10, 2025.10 and 2026.10 check the icons, tooltips, lists and dictionary editors of the four activities.
   Save, reopen and check the bindings.

## Check the coding agent activities

The [tests](../tests/Super.CodingAgents.Activities.Tests) run whole workflows with a program that stands in for the agent, in a
.NET test host on Windows and Linux. **No real agent has run.** The options and output formats come from the
[documentation](coding-agents-design.md#documentation-that-was-read) of the vendors. The following checks need an account with the vendor, cost money
and are all open. Use a folder with synthetic files. Record the versions of the agent, the Robot and Studio in
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **One run of each agent.** Run the [sample](../samples/coding-agents/README.md) with Claude Code and once with Codex. Expect an answer
   that follows the schema, tokens above zero and one audit record. Compare the costs with the console of the vendor.
2. **Read only.** Ask for a new file. Expect none, with both agents. Repeat with **Edit files** in the scope and in the project, and ask
   for a file outside the working folder too. That one must not appear.
3. **Settings in the folder.** Put a hook and an allow rule into `.claude/settings.json`, a server into `.mcp.json`, a hook into
   `.codex/config.toml` and a skill into `.agents/skills`. None of them may have an effect.
4. **Environment.** With Codex, ask for the names of all environment variables. Expect no `UIPATH_` variable and no API key.
5. **Limits.** Set **Max turns** to 1 for a task that needs more. Expect the code `error_max_turns`. Set **Timeout** to 20 seconds, then stop a job
   and kill another one. No process of the agent may remain, on Windows and in a Linux container.
6. **Sessions.** Keep a session and continue it in a second run with another working folder, once with each agent. Check that the agent still knows
   the first question and that it sees and changes only the files of the new folder. With Claude Code the second audit record has only the new costs.
7. **Installation.** Start Claude Code from its native installer and from npm on Windows, as an attended and as a service-mode Robot.
   Check the Windows sandbox of Codex under the Robot account.
8. **Trace.** Turn on the telemetry of Claude Code and check that its spans have the trace ID of the job.
9. **Studio.** In 2024.10, 2025.10 and 2026.10 check icons, tooltips, lists, dictionary editors and the project setting. Save and reopen.

## Check the data protection activities

The [tests](../tests/Super.DataProtection.Activities.Tests) run in a normal .NET process on Windows
and Linux. None of the following checks has been done. Use the
[sample](../samples/data-protection/README.md) with new test keys and synthetic values. Attach the
Robot and Studio versions with a sanitized result to
[#101](https://github.com/marius-bughiu/super-activities/issues/101).

1. **Sample on a Robot.** Run both files on a Windows Robot and on a Linux Robot with the same
   assets. All four outputs must be equal, and each Robot must restore the token of the other.
2. **Credential asset.** Read both keys with **Get Credential**. Swap them. The error must not show a
   key, a token or an address in the job log or in the job details.
3. **Verbose log.** Set the log level to Verbose and run the sample. Search the job log for
   `example.org`, `4111` and both keys. Repeat without the `Private:` prefix, with **Private** selected
   in a Windows project and with the activity in an invoked file. Record which setups show
   arguments, including the caller's.
4. **Join with telemetry.** Turn on the `hmac` mode with the asset of the sample. Capture a test address
   and compare the exported text with the output of Hash for Join.
5. **UiPath's own hash.** Hash the same value with the coded cryptography service and with **Hash Text**, as
   described in [the comparison](data-protection.md#why-there-is-a-separate-hash-activity). For Hash Text, use the
   encoding ISO-8859-1 and a value with an accent. Record the version of the UiPath package, whether Studio
   shows **Encoding** and the format of both results.
6. **Studio.** Check icons, tooltips, required fields and the list of **Format** in all five activities.
   Bind an array to **Detectors** and **Findings** to a variable. Save, close and reopen the workflow.

## Verify the unattended proxy route

Use an approved test receiver and synthetic credentials. Record the Robot
build, OS, .NET runtime, proxy type and whether the executor uses the intended
account. With [Outbound HTTP](outbound-http.md) in system mode, run Check Super
Connections under that account and inspect the corresponding proxy access log.
Repeat with the machine's `UIPATH_APPLY_SERVICE_PROXY` setting changed by
the administrator and the Robot Service restarted. Compare the routes with
explicit and direct modes. Verify that Get Super Status returns the latest
result without another request. Retain only sanitized status and route evidence.
This service-mode comparison remains unverified.

## Verify messaging on a licensed test Robot

None of these checks has been run. The automated tests run in process. They use a simulated Kafka
cluster and replaced Azure clients, and containers of Kafka and RabbitMQ on Linux. Use a test broker,
synthetic messages and the [messaging guide](messaging.md). Record the Robot build, the package versions
and the project target with each result.

| Check | Expected result |
| --- | --- |
| Publish one Kafka message from Studio, from an unattended job on Windows with Robot 24.10 and 2026.10, and from a Linux Robot | The message arrives. If the native library cannot be loaded, the error names librdkafka and the platform. |
| Open the six activities and the three connection scopes in Studio 2024.10, 2025.10 and 2026.10 | Icons, labels, tooltips and bindings survive saving and reopening. **Body** accepts activities, and every message activity can be dropped into it. A new activity has a name that starts with `Private:`. |
| Set the log level to Verbose. Put a synthetic marker into the body, a header, the password and the Service Bus connection string. Add a For Each and an Assign to the scope, once with the prefix `Private:` and once without. | The marker appears for none of the messaging activities and for no step with the prefix. Note what the steps without it show. |
| Capture arguments with App Insights and Super Initialize in the same process | Telemetry has the names and states of the steps in the scope, without values and fault messages |
| Run the [dispatcher sample](../samples/messaging-dispatcher/README.md) against a queue with unique references, and end one job between Add Queue Item and Acknowledge Message | One queue item per message. The next job acknowledges the repeated message and goes on. Record the type and text of the error that Add Queue Item raised. |
| Stop a job from Orchestrator during a long Receive Messages, with **Should Stop** in the other branch of a Parallel | The job ends in seconds, and another consumer receives the open messages |
| Kill a job that holds messages | They come back when RabbitMQ notices the lost connection, when the Service Bus lock expires and about 20 seconds later with Kafka |
| Connect to Kafka with TLS and each sign-in method. Repeat with a certificate from a private CA and with a wrong password. | `ssl.ca.location` makes the private CA work. The codes are `Local_Ssl` and `Local_Authentication`. |
| Connect to RabbitMQ on port 5671 with a trusted certificate, an untrusted one and another host name | Only the first one connects |
| Hold a Service Bus message longer than its lock, once within **Maximum processing time** and once beyond it | Acknowledge Message succeeds the first time and fails with `MessageLockLost` the second time |
| Dead-letter one Service Bus message and leave another one open when the scope ends | `orders/$DeadLetterQueue` has the first with its reason and description. The second comes back at once with a higher delivery count. |
| Use the Service Bus package in one project with the Office 365, Mail and Azure activities, and sign in with each of them | All of them work. Record the restored versions of `Azure.Core` and `Microsoft.Identity.Client`. |
| Use a connection scope in the Main of an Orchestration Process, inside a No Persist Scope. Then add Wait for Job and Resume to its body. | Messages arrive in the first run. Studio and the CLI refuse the second version, and a job with it fails before it connects. |

## Verify security events on a licensed test Robot

None of these checks has been run. The automated tests use stand-ins for the Robot and for the
UiPath activities, and the [archive check](../tools/siem/README.md) reads type names only.
Use the [sample process](../samples/security-events/README.md), a private test folder and
synthetic values. Record the Robot build, the package versions and the project target with
each result.

| Check | Expected result |
| --- | --- |
| Run the sample unattended on Windows with Robot 24.10 and 2026.10 | Six records in one file. One for each of the four activities, with the job key, process version, machine and user of the job in Orchestrator. |
| Compare each recorded type with the default map | The runtime reports the same type names as the archives. Pay attention to HTTP Request and the generic Invoke PowerShell. |
| Add Get Username/Password with an Orchestrator credential and with the Windows Credential Manager. Allow inputs and rename one of the steps to a name without `password`. | One `credential.read` each and no credential value or name. Only the renamed step can show the Orchestrator folder. |
| Add Office 365 Send Email and Use Application/Browser | One `mail.send`, also for a saved draft, and one `ui.target` for each card |
| Add an Integration Service step with a `securityEvent` rule for its display name | One record with the event from the rule. Without the rule there is none. |
| Allow inputs with `SUPER_SIEM_CAPTURE_INPUTS=true` | Only the asset name and folder are added to the credential record |
| Let Start Process fail, once inside and once outside a Try Catch | One `Faulted` record with the exception type. `run.faulted` follows only outside the Try Catch. |
| Send HTTP Request to a host that does not exist, once with **Continue on error** set to `True` and once to `False` | `Closed` with `True`, although the request failed. `Faulted` with an exception type with `False`. Note any difference. |
| Put three Get Credential steps into a **Parallel** whose condition is true after the first one | One record. The two steps that never ran leave none. |
| Stop a job from Orchestrator during a long HTTP request and kill another one | Note which outcome the request gets and which final record is missing. Records written before the stop remain. |
| Suspend and resume a long-running process | A new file after the resume, with the same workflow instance ID |
| Run several jobs at once with a small MaxFiles value | No running job loses its file. The number of files falls to the limit afterwards. |
| Read, move and delete files with a log collector on Windows | The collector can read a file while the job writes. The job continues in a new file after a move. |
| Inspect the folder permissions on Windows and in a Linux container | Only the Robot user, the collector and administrators can read the files |
| Open the activity cards of this package in Studio 2024.10, 2025.10 and 2026.10 | Icons, labels, tooltips, the note and the bindings survive saving and reopening. **Event Properties** opens the dictionary editor and keeps a text row and an integer row. **Project Settings → Super Security Events** shows two settings and rejects invalid text. |
| Call a coded workflow that uses these services | Document whether any record appears. The [adapter](coded-workflows.md) records steps, not the activities of a service. |

## Verify the Splunk destination

**Every check below is unverified.** The automated tests of the [Splunk destination](splunk.md) use a model of
the collector, written from Splunk's documentation and from answers of version 10.6.2 that others published. The [container job](../tools/integration/README.md#splunk-enterprise)
in CI covers the first three rows as soon as the repository owner accepts Splunk's terms. Until then it is skipped.

| Check | Expected result |
| --- | --- |
| Send events to Splunk Enterprise with a configured index, source type and host, with and without gzip | All names match and `_time` equals the time of the event to the millisecond |
| Restart Splunk Enterprise while events wait for an acknowledgement. Repeat with `kill -9` for `splunkd` and with a restart in the last seconds of a job. | Each event is present after `dedup event_id`. The Robot log has no loss. For the last seconds, record how long Splunk is away and which events are missing. |
| Use a disabled token and an unknown index | The documented codes 1 and 7. Events before and after the refused one arrive. Record the `invalid-event-number` of code 7, which counts from one in version 10.6.2. |
| Repeat with a token of Splunk Cloud Platform on AWS and on Azure or Google Cloud, without acknowledgements | The address works and requests of up to 1 MB are accepted |
| Turn HEC off in its global settings | One message. Record whether the port closes or answers with a code. |
| Put two indexers behind a load balancer and turn on acknowledgements | Every event arrives also without a rule. Record the rule that keeps a client on one indexer |
| Run an unattended job with Robot 24.10 and 2026.10. Supply the token through **Credentials**. | **Delivered** is true and the token is neither in the Robot log at Verbose level nor in the job details |
| Search in Splunk Enterprise Security after mapping the [field names](splunk.md#field-names) | The events appear in the named data models |

## Verify the Orchestrator forwarder

**Every check below is unverified.** The automated tests of the [forwarder](orchestrator-events.md) use a model of
Orchestrator and published example answers. Use a test tenant with synthetic jobs and a test account. Record only the
deployment, the versions, the scopes and the result.

| Check | Expected result |
| --- | --- |
| Run the [Super Audit Forwarder](../samples/super-audit-forwarder/README.md) for the tenant audit with a Robot token on Automation Cloud and on standalone 2025.10 and 2026.10. Record the scopes that the Robot grants. | The entries match the audit page. HTTP 403 without Audit: View |
| Forward the jobs of a folder on the same three deployments | Each job has one event for its creation, start and end, with the times of the job page |
| Change the checkpoint with a Robot token and with an external application that has only Assets: View and Edit | The value changes, and the description and tags of the asset stay |
| Read the organization audit with `PM.Audit.Read` on Cloud, and on standalone with the name and with the ID of the organization | The entries match the audit page. Record which path works and the order of the answer. |
| Read the new audit pages of an organization that has them | The same number of entries as on the page, also with more than 200 |
| Save the answers of all four lists without real names and compare them with the [test files](../tests/Super.Siem.Activities.Tests/Contracts/README.md) | The same fields, and times in UTC |
| Create entries while a run reads several pages | No entry is missing after the next run |
| Stop the job while it sends, then let the trigger start it again | No entry is missing. Repeated ones have the same `security.id`. |
| Suspend and resume a job, and disconnect a Robot while a job ends | Record the start and end times that Orchestrator shows. Set the overlap accordingly. |
| Start jobs until Orchestrator answers with HTTP 429 | The run waits and completes. Record the limit for a Robot token. |
| Search the destinations for the test values of job arguments, also with **Include Raw Record** | No match |
| Open the three activity cards in Studio 2024.10, 2025.10 and 2026.10 | Icons, labels, the note, the list of sources and the bindings survive saving and reopening |

## Verify the Microsoft Sentinel destination

**Every check below is unverified.** The automated tests of the [Sentinel destination](sentinel.md) use a model of the Logs Ingestion
API and of the token endpoints, written from Microsoft's documentation. CI compiles the Azure template and does not deploy it.
Nobody has run the queries. Use a test subscription and synthetic data. Issue
[#254](https://github.com/marius-bughiu/super-activities/issues/254) tracks the other checks with Azure.

| Check | Expected result |
| --- | --- |
| Deploy the packed template with `createWorkspace=true` into an empty resource group. Deploy it a second time without this parameter. | Both succeed without a manual step. The outputs work as settings. |
| Deploy with `retentionInDays=90` and `totalRetentionInDays=730`, deploy again with the same values and then without them | The table has 90 and 730 days after the first two deployments. After the third one it has the default of the workspace. |
| Deploy it with `privateLink=true` into the group of a workspace that exists | The settings of the workspace stay. The output is the address of the data collection endpoint. |
| Send one event of each kind with a client secret, a certificate, a managed identity of an Azure VM and one of a server with Azure Arc | All events are in `SuperSecurity_CL`. Every field has its value and type, and `AdditionalFields` is empty. `TimeGenerated` equals `EventTime`. |
| Repeat with workload identity federation and with a user-assigned identity | The same. Record how long the token in the file lasts. |
| Send events before the role assignment, right after it and with the ID of a wrong rule | HTTP 403 and 404 with their messages. Record the delay until the first 204. |
| Send a request of nearly 1 MB, and more than 12,000 requests per minute to one rule | The first one is accepted. The others get 429 with `Retry-After`, and every event arrives. |
| Send an event that is three days old, and one with a field that the rule does not know | `TimeGenerated` is the time of arrival. The other field is missing, and the metric for dropped columns counts it. |
| Run `SuperSecurity(starttime=ago(1h))` on a table with more than 30 days of events | The query details show a time span of hours and not of the whole table. Events that arrived twice are in the result once. |
| Run `SuperSecurity()`, both ASIM parsers and `_Im_AuditEvent` with each filter | No error. Microsoft's [ASIM tester](https://learn.microsoft.com/en-us/azure/sentinel/normalization-develop-parsers#test-parsers) reports no missing mandatory field. |
| Remove public access from the network of a Robot and use a private link | The events arrive. **Check Super Connections** reports the route. |
| Use Azure Government and Azure operated by 21Vianet | The sign-in and the endpoint of each cloud work |
| Run an unattended job with Robot 24.10 and 2026.10. Supply the secret through **Credentials**. | **Delivered** is true and the secret is neither in the Robot log at Verbose level nor in the job details |

## Verify the detection rules

**Every check below is unverified.** The tests run the [Sigma rules](../detections/README.md) with an evaluator of this repository. They
read the KQL and SPL queries but do not run them.

| Check | Expected result |
| --- | --- |
| Convert all rules with the Sigma command line tool and the two pipelines | No error, except for the three `mr_` files with the Kusto plugin. The query for `policy_not_enforced.yml` contains `PolicyBlocked == false`. |
| Load the [samples](../detections/samples) into Sentinel and Splunk with the steps below, and run the rule or query of each file | The part `no_match` gives no result, and the part `match` gives the ones in `expected`. In a file without `expected`, a rule with `mr_` gives one result, and any other rule finds each record of `match`. |
| Deploy `detections/sentinel/rules.bicep` twice, then with `enabled=true` | Eight rules, first off and then on. No rule is there twice. |
| Install the Splunk add-on and search for events from the HTTP Event Collector and from a file | The same short names on both routes |
| Change a role, a user, a credential store and a webhook, delete ten assets and start a job from Studio in a test tenant | The names of component, action and source are the ones in the rules. Record how many entries a deletion of several objects writes. |
| Turn the forwarder off on a robot that sent events before, and run a job there. One day later, run three more jobs there. | The query for jobs without security events lists each job in the hour that begins ten minutes after the event of its end arrived. After the three jobs, the query for quiet robots lists the machine. |

Most queries look at the time at which a record arrives, so the samples give wrong results if you load everything at once.
Use a test workspace and a test index.

1. Load each part of a file alone into an empty table or index. The parts use the same names of jobs, machines and users.
2. Move all times of a part by the same number of whole hours, so that its last record is less than one hour old. The counting
   rules use fixed periods, and another shift can split a group.
3. In the files that start with `new_`, load the older days first and the last day more than one hour later. The queries take
   everything that arrived within the last hour as new.
4. Run the rule or query for the last 14 days and within one hour after the last record arrived. For
   `jobs_without_security_events`, wait ten minutes first. The query gives the events of a job this time to arrive.

## Verify the syslog destination

**Every check below is unverified.** The automated tests of the [syslog destination](syslog.md) use a receiver of their own on the same
computer. They compare the messages with the published formats. No SIEM has parsed one. Use synthetic data. Issue
[#90](https://github.com/marius-bughiu/super-activities/issues/90) tracks these checks.

| Check | Expected result |
| --- | --- |
| Send one event of each kind to rsyslog and to syslog-ng over TLS, with `octet-counting` | Every message arrives once. The receiver finds the host, `super-activities`, the process ID and the name of the event. |
| Repeat with `newline`, with plain TCP and with a message of the longest allowed size | The same |
| Demand a client certificate. Send with the right one, with a wrong one and with none. | Only the first job delivers. The Robot log of the others has one message. |
| Restart the receiver while a job sends events | Every event arrives. Copies have the same ID. |
| Use a name with two addresses and drop all packets to the first one in a firewall | The first batch arrives at the second address about 2.5 seconds later than usual. The other batches lose no time. |
| Send CEF to ArcSight or another product that reads it, with a backslash, an equals sign and a line break in a step name | Every key of the [table](syslog.md#cef) has its value |
| Send LEEF to QRadar with each framing | QRadar shows the time, user, category and severity. Record which framing its TLS and TCP inputs accept, and the longest message. |
| Run an unattended job with Robot 24.10 and 2026.10 on Windows, with a private authority in the store of the machine | **Delivered** is true. A certificate for another name gives one message and no event. |

## Verify OpenTelemetry traces

**Every check below is unverified.** No licensed Robot, Studio, Orchestrator or hosted backend was
available when the [exporter](opentelemetry.md) was written. The automated tests use a workflow host
with a Robot API double. Use a test collector, synthetic data and the
[sample](../samples/opentelemetry/README.md) on Robot 24.10 and 2026.10. Record the Robot build, .NET
runtime, loaded `System.Diagnostics.DiagnosticSource` version and package versions with each result.

1. **Load.** Run the sample on Windows and cross-platform executors, attended, unattended and in a
   container. Expect `OpenTelemetry` in `sinks`, no binding error and one trace.
2. **Tree.** Compare the trace with the sample's README. Then add **Invoke Workflow File**, isolated
   and not isolated, and record which activities appear and below which span. Give one step an input
   that fails, such as `CInt("x")`. Its span must have the status Error and `activity.started` set to
   `false`.
3. **Outcomes.** Let one job fail, stop another from Orchestrator and kill a third. Record the status
   of the job span or the absence of a trace.
4. **Variables.** Set `OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_SERVICE_NAME` on the machine. With Robot
   25.10 or later also set them in the **Environment Configuration** of the process and then of the job.
   Older Robots do not support that field. Confirm that the variables override project settings and record
   which place wins. Repeat with an attended job, which can use an executor that started before the job.
   Check whether standalone Orchestrator offers the field.
5. **Secrets.** With Robot 25.10 or later supply the headers as `%ASSETS/OtlpHeaders%`. With an older Robot
   use **Headers asset** and **Credentials**. Confirm that the collector receives the asset's value and that
   the Robot log at Verbose level and the job details do not show it.
6. **Outage.** Stop the collector. Compare the job's duration with **Flush timeout** and check that the
   job keeps its result. Repeat with a collector that accepts connections and never answers. Then run a job
   that starts two isolated workflows with a Super Initialize of their own, and expect one wait for each.
7. **UiPath tracing.** On Robot 2026.10 run with the platform's activity tracing on and off, as in the
   [execution checks](#verify-execution-on-a-licensed-test-robot). Confirm that both traces arrive and that
   neither contains requests of the other.
8. **Studio.** In 2024.10, 2025.10 and 2026.10 check the **OpenTelemetry** page in Project Settings.
   Values must survive save and reopen for Debug and Run, and **Headers asset** and **API key asset** must refuse a literal.
   The **Preset** list must show twelve entries.
   Select **Activity hierarchy** and **Activity faults** on Super Initialize and reopen the workflow.
9. **Proxy.** Set `HTTP_PROXY` to a test proxy, leave `NO_PROXY` unset and send the sample to a collector
   on `127.0.0.1`. The trace must arrive, and the proxy's log must show no request for it. Repeat with a
   proxy in the Windows settings of the account that runs the job.
10. **Backends.** With a test account send the sample to each [backend with a preset](opentelemetry-backends.md). Enter only the
    preset, the address that the vendor shows and the key. Check the tree, the status, the exception event and the
    resource fields. For Azure Monitor use a Collector with a Microsoft Entra identity. For Elastic confirm that HTTP with
    protobuf is accepted. For Datadog compare the address for traces with the example in the guide. Sentry must show no
    exception event, and Prometheus must get metrics only.

### Verify custom spans

**Every check below is unverified.** Use the [custom span sample](../samples/custom-spans/README.md) with synthetic data.

1. **Designer.** In Studio 2024.10, 2025.10 and 2026.10 drag **Start Span**, **Add Span Attributes**, **Add Span
   Event** and **Record Exception** into a workflow. Drop two steps into Start Span. Add rows with text, a number and an
   expression, choose a kind and a target, save and reopen. Check the order of the steps, the rows, the icons and
   the tooltips. Enter the name `otel.test` and expect a validation error.
2. **Robot.** Run the sample on Robot 24.10 and 2026.10 and compare the trace with its README. Let a step in Start Span fail
   without a handler. The job must fail with the original exception and stack trace.
3. **Application Insights.** Run the sample with the App Insights package and compare the tables and the queries
   with the [guide](custom-spans.md#application-insights).
4. **Pause.** Put a **Wait for** activity of a long-running workflow into Start Span. Expect one span with the same name in each part.

### Verify log messages

**Every check below is unverified.** Turn on **Send log messages** and use a test collector and synthetic texts.

1. **Studio.** In 2024.10, 2025.10 and 2026.10 check **Send log messages** and the list of **Minimum log level** in Project Settings. Values must
   survive save and reopen for Debug and Run.
2. **Robot.** On Robot 24.10 and 2026.10 run one Log Message for each level, one without a level and one with a number as its message.
   Compare the text, the level and the span with the Robot log. The Robot log must not change. Repeat with the logging level of the
   Robot set to **Error**. The messages must still arrive.
3. **Private.** Set **Private** on a Log Message and on a container around another one. Neither text may leave.
4. **Invoke Workflow File.** Log in a file that is invoked without **Isolated** and in an isolated one. Record which messages arrive and which
   span they name.
5. **Backends.** With a test account send messages to each [backend that takes logs](opentelemetry-backends.md). Open a message from its
   span and the span from its message.

### Verify metrics

**Every check below is unverified.** Use the [metrics sample](../samples/metrics/README.md) with synthetic data.

1. **Designer.** In Studio 2024.10, 2025.10 and 2026.10 drag **Record Metric** and **Increment Counter** into a workflow. Add a row, choose
   **Gauge**, save and reopen. Check the rows, the icons and the tooltips. Enter the name `1st` and expect a validation error. In Project
   Settings, check the four settings for metrics.
2. **Prometheus.** Send the sample to Prometheus 3 with its OTLP receiver, ten times in a row and then from three jobs at the same time.
   Run the [queries](metrics.md#queries). `invoice_pages_total` must have increased by 78, and `count(target_info)` must be at most 3 for the process.
3. **Queue activities.** On Robot 24.10 and 2026.10 run a REFramework process with successful, business and application
   results. Expect `transactions.completed` with the name of the queue, and `transaction.duration` close to the time in Orchestrator.
   Repeat with an empty queue. If the queue name is missing, the item has no public property `QueueName`.
   In the REFramework both activities are in files that **Invoke Workflow File** calls without **Isolated**. Run Super Initialize in
   the main workflow only, then also in both files. Each time expect one `job.duration` for the job and one `transaction.duration` for each item.
4. **Retry Scope.** Let a scope fail twice and succeed. Expect one attempt with `retry.repeated` `false` and two with `true`.
5. **Identity.** Run an attended and an unattended job at the same time, also with different users on one computer, and jobs in containers.
   Compare `service.instance.id` with the [guide](metrics.md#which-job-a-value-belongs-to). Repeat with
   `OTEL_RESOURCE_ATTRIBUTES=service.instance.id=robot-7` for the whole computer. Two users must still get different IDs. End a job from the Task Manager and check that the next one uses its place.
6. **Delta backends.** Send the sample to Azure Monitor through a Collector, and to Datadog, Dynatrace, New Relic, Elastic and Splunk
   Observability. Compare the sum of `invoice.pages` for jobs one after another and at the same time. In Azure, check how a histogram with fixed limits
   is stored and queried.
7. **Long job.** Run a job of ten minutes and expect new values each minute. Stop the backend for two minutes in the middle. The sums must
   be complete at the end. Suspend a long-running workflow and expect
   `job.duration` with the outcome `Suspended`.

## Verify Application Insights transactions

**Every check below is unverified.** No Azure resource, licensed Robot or Studio was available when the
[requests, dependencies and exceptions](app-insights-transactions.md) were written. The automated tests decode
what the exporter sends to a local endpoint. Issue [#254](https://github.com/marius-bughiu/super-activities/issues/254)
tracks the live checks. Use a test resource, synthetic data and the [sample](../samples/opentelemetry/README.md) on
Robot 24.10 and 2026.10. Record the Robot build, the loaded `System.Diagnostics.DiagnosticSource` version and the
package versions.

1. **Load.** Expect `AppInsights` in `sinks` and no `SUPER-D020` warning on Windows and cross-platform executors.
   Repeat with the platform's activity tracing on.
2. **Tree.** Open the job in end-to-end transaction details. Compare it with the sample's README. All rows must have one
   `operation_Id`, and `operation_ParentId` of each dependency must be the `id` of its parent.
3. **Failures.** The handled fault must be an exception with `fault.handled` set to `true` in a successful request.
   Then let a job fail, and stop another from Orchestrator. Check `success` and `resultCode` and the lists under
   **Failures**. Suspend a third job and resume it. Expect [an unfinished request](app-insights-transactions.md#jobs-that-pause)
   and a second one with the same `operation_Id`.
4. **Role.** Add a Track Event. `cloud_RoleName`, `cloud_RoleInstance`, `application_Version` and `operation_Id` of the
   event must match the request. Repeat without Super Initialize and expect no operation. Record how Application Map
   draws the process.
5. **Legacy events.** Turn the setting on and run the [query of version 1](../README.md#queries-on-legacy-events).
   Compare its rows with the dependencies of the same job. Then turn it off and expect no rows from new jobs.
6. **Upgrade.** Take a project with version 1 through the
   [migration steps](app-insights-transactions.md#move-from-the-events-of-version-1). Expect the `SUPER-D010` warning before
   step 4 and none after it.
7. **Cost.** Compare `_BilledSize` per table for the same number of jobs with version 1, with version 2 and with version 2
   and **Legacy events**. Include jobs below and above 30 seconds.
8. **Caller.** Start a job through an instrumented service that passes `traceparent` as an argument. Expect one transaction.
   Repeat with an unsampled caller and a Track Event, and expect only the event.
9. **Outage.** Block the endpoint. Compare the job's duration with **Flush timeout** and check that the job keeps its result.
   With **Allow offline storage** on, restore the endpoint, run another job and expect the first request once.
10. **Studio.** In 2024.10, 2025.10 and 2026.10 check **Capture exception messages** and **Legacy events** in Project
    Settings. Values must survive save and reopen for Debug and Run.
11. **Long values.** Set **Longest value sent** to 20,000 and send a property of 10,000 characters, one of 100 and an event name of 600
    with Track Event. Expect the [marker and the length](app-insights-transactions.md#long-names-and-values) in the first and in the
    name, and `truncated=2` in the run summary. Repeat without Super Initialize and expect one `SUPER-D031` line. Record the
    longest event name that the table keeps, because Microsoft does not document this limit. Send the same name and properties
    with [Add Span Event](custom-spans.md) and expect the same row.
    Then set **Longest value sent** to 300,000 and send 40,000 synthetic characters as `gen_ai.input.messages` with
    **Use versioned dimensions** off. Expect all of them in `AppGenAIContent`, with no marker.
12. **Daily cap.** On a test resource set the cap to its lowest value and run jobs until it is reached. Record what the
    job logs, what **Get Super Status** counts and whether the alert query finds the stop.

## Verify the Application Insights workbook

**Every check below is unverified.** Nobody has deployed the [template](app-insights-workbook.md) or run its queries. CI compiles the template and
compares the names in the queries with the telemetry conventions. There is no engine for KQL in the tests. Use a test
subscription and synthetic data. Issue [#254](https://github.com/marius-bughiu/super-activities/issues/254) tracks the other checks with Azure.

| Check | Expected result |
| --- | --- |
| Deploy the packed template with `createResources=true` into an empty resource group. Deploy it a second time with the same parameters. | Both succeed. The resource refuses telemetry with the connection string alone, and the workspace has the cap and the retention. |
| Deploy it into the group of a workspace that exists | `what-if` lists the functions, the workbook and three alert rules that are off. The settings of the workspace stay. |
| Call each function without data and then with a finished, a failed, a suspended and a canceled job, and with a job that calls an isolated workflow | No error. `SuperJobs` has one row for each job with the state that Orchestrator shows. The columns and their types match the guide. |
| Call `SuperFailedJobs` with and without **Activity faults** | The activity of the exception is there with the setting and empty without it. `WorkflowFile` is the file of the run in both cases, also if an invoked file contains the activity. |
| Let a long job call an isolated workflow that fails, and handle the failure. Call `SuperJobs` while the job still runs and after its end, with and without the trace context of the caller | With the context the job is `Unfinished` and then `Closed`, and no alert names it. Without it the job can show the failure while it runs, and is `Closed` at the end. |
| Repeat this with a job that pauses after the call and resumes | The run time and the number of parts leave out the isolated workflow |
| Handle the failure of an isolated workflow and end the job with **Terminate Workflow** | `SuperFailedJobs` has `Terminated` as `ExceptionType` and no activity |
| Pause a job during a queue item | `SuperQueueItems` has the state `Executing`, and the workbook does not count the item |
| Call `SuperJobTimeline` with a key in upper and in lower case, with Track Event in the job, while the job runs and after its end | The rows and their order match the transaction in the portal. The event is there before the request. |
| Start a job with Track Event through a [caller that does not record its trace](trace-context.md#when-the-caller-does-not-record-its-trace), with and without **Use versioned dimensions** | `SuperJobTimeline` shows the event with the setting, and without it only if a record of another Super package names the job. `SuperJobs` and the workbook do not have the job. |
| Call `SuperLegacyActivities` with **Legacy events** on and off, with and without **Use versioned dimensions** | Rows only while the setting is on, with the same columns in both forms |
| Open the workbook from the workspace. Change each parameter, choose one process, several and all. | Every section loads. The numbers match the functions. |
| Turn the rules on with an action group. Let three jobs fail, and one job that ran for more than two hours with `failedJobs=1`. | One alert for each process, which resolves itself after the hour |
| Name a process in `expectedProcesses` and stop its schedule. Name another that never ran. | An alert for the first after `silenceInHours` and for the second at the next evaluation. Both end after the next job. |
| Set the cap to its lowest value and reach it | `super-daily-cap` raises an alert |
| Compare the invoice for the rules after a month | It matches the [cost](app-insights-workbook.md#cost) in the guide |

## Verify the signed policy

**Every check below is unverified.** The automated tests use a simulated Orchestrator, a simulated Robot and local files. Follow
the [guide](signed-policy.md#start) with a synthetic policy, a new test key and a private test folder. Record the Robot
build, the project target and the Orchestrator version.

| Check | Expected result |
| --- | --- |
| Read the policy from a text asset on Robot 24.10 and 2026.10, on Windows and cross-platform | The startup line has the ID, version and hash of the policy. Record whether the scope `Orchestrator` works. If not, try others with `Super.Policy.Scope`. |
| Repeat with a file in an Orchestrator bucket, in Azure and in Amazon S3 | The same line. Record `RequiresAuth` and the header names of the response of `GetReadUri`, without values. |
| Remove Assets: View, then Storage Files: View from the role of the robot account | `SUPER-D036` with `http_403` or `unreachable`. Record which permissions are really necessary. |
| Paste a signed policy of about 200 KB as an asset | The hash is the same. Record a limit of the Orchestrator page, if any. |
| Change one character of the asset, with `Open` and with `Closed` | One `policy.rejected` event each. Only `Closed` faults the job in Super Initialize. |
| Block Orchestrator after a good run, with `Super.Policy.MaxAgeMinutes` 0 | The cached policy applies. The job waits at most about five seconds longer, also with several workflows. Record whether a workflow that is not isolated reads the policy again. |
| Put an older version back | `old_version`, on each machine that has a cache |
| Set `CaptureLevelLimit` in the policy and a higher level in the project | `SUPER-D038` names the key. The telemetry has no arguments. |
| Require the audit trail and limit the MCP servers and the AI budget in the policy, below the values of the project | The chain has the policy in its records. The MCP call and the call above the budget are refused, and `SUPER-D038` names both keys. |
| Read the policy as an unattended robot, as an attended user and with a serverless robot | Record where the cache lies and whether it survives between jobs |

## Verify AI audit records on a licensed test Robot

None of these checks has been run. The automated tests run the [sample](../samples/ai-audit/README.md) with a stand-in for
the Robot and a simulated model. Use synthetic prompts and record the Robot build and the package versions.

| Check | Expected result |
| --- | --- |
| Run the sample once for each value of `in_Simulate` on Windows and in a cross-platform container, with Robot 24.10 and 2026.10 | One `ai.call` for each job, with the job key, process version, machine and user of the job in Orchestrator |
| Look for `activity.id_ref` in the records of a published process and of a run from Studio | Note whether the field is there and matches the `IdRef` in the XAML file. It can get lost during compilation. |
| Put the sample into a workflow that **Invoke Workflow File** calls, isolated and not isolated | Note where `activity.path` begins |
| Replace the simulation with **Content Generation** of UiPath GenAI Activities | The object has a model, an ID and token counts under the names in the [mapping table](ai-audit-records.md#map-the-output-of-uipath-activities). Note any difference. |
| Stop a job from Orchestrator during a call and kill another one | A custom activity that reports in `EndExecute` leaves a `canceled` record after the stop. The killed job leaves none. |
| Open **Write AI Audit Record** in Studio 2024.10, 2025.10 and 2026.10 | Icon, labels, tooltips, the list of outcomes and the bindings survive saving and reopening. An activity without an outcome shows an error. |
| Bind **Input tokens**, **Cost**, **Duration** and **Decision time** to nullable and to plain variables | Studio accepts both. An empty nullable variable leaves the field out. |
| Set the Robot's log level to Verbose and run the sample | The log has no prompt and no answer from the steps that start with `Private:` |
| Call a test address that answers with status 500 with **HTTP Request**, with **Continue on error** on and off | Note whether it throws an exception and what `StatusCode` holds. The [recipe](ai-audit-records.md#find-failures-that-the-activity-hides) writes `failed` in both cases. |
| Rename the steps without `Private:` and turn on **AI text previews** in Project Settings | The records have previews of at most 256 characters without the test email address |

## Verify the audit trail

**Every check below is unverified.** The automated tests of the [audit trail](audit-trail.md) use local servers that
check each request, a test time-stamping authority and a stand-in for the Robot. No request has reached a live Azure tenant or AWS
account. Azurite is no replacement here: it has no retention policies, and the trail signs in only with Microsoft Entra.
Issue [#254](https://github.com/marius-bughiu/super-activities/issues/254) tracks live checks. Use a test tenant, a test
account and synthetic data, with retention times of one day.

| Check | Expected result |
| --- | --- |
| Run a job with Key Vault and an unlocked container, with an application certificate, a secret and a managed identity of an Azure VM | One blob for each chain. `super audit verify` exits 0 with the downloaded public key. |
| Assign only the two [custom roles](../samples/audit-trail/README.md). As the Robot identity try to back up, update and delete the key and to read, overwrite and delete a blob. | Signing and adding work. Each other call answers with status 403. |
| Repeat with a key in Managed HSM and with a private endpoint | Record the result |
| Lock the policy of a test container. As owner try to delete a blob, shorten the policy and turn off the append setting. | All three fail. The next job still adds its blocks. |
| Run a job with AWS KMS and a bucket with Object Lock, with an access key and with the role of an EC2 instance | One object for each checkpoint in compliance mode with the expected date. Verification exits 0. |
| Use the sample policies. As the Robot role call `GetPublicKey`, `ScheduleKeyDeletion`, `GetObject` and `DeleteObjectVersion`. As root try to delete a locked version. | All fail |
| Set `TimestampUrl` to a public authority | Verification with `--timestamp-ca` exits 0 |
| Change, remove and reorder a line in a downloaded copy | Exit code 1 and the first bad record |
| Block the key service in the firewall for one job and allow it for the next one on the same Robot | The first job ends within `FlushSeconds`, keeps its result and logs `SUPER-D030`. The next job delivers both chains. |
| Kill a job from Orchestrator and run another one | A chain with the end `abandoned` |
| Suspend and resume a long-running process, on the same and on another machine | One chain for each part and no finding |
| Run an isolated child with and without Super Initialize, and parallel branches | The chains that the [table](audit-trail.md#which-chain-a-record-belongs-to) names. Record whether `audit.child_executor` is there. |
| Run **Send Security Event** with the forwarder off and on | The chain has the event both times and **Accepted** is true |
| Compare a folder with `--orchestrator` after one job without the package | `no_chain` for that job only |
| Repeat a job on Windows with the [FIPS policy](#windows-fips-policy) and on a cross-platform Robot | The same result |

## Verify evidence

**Every check below is unverified.** The automated tests of [evidence](audit-evidence.md) use replaced services and local
folders. Use the test tenant and account of the [audit trail](#verify-the-audit-trail) and synthetic files.

| Check | Expected result |
| --- | --- |
| Attach a file of 10 bytes, 100 MiB and 4 GiB with the custom storage role and a locked container | One block blob for each. `super audit verify` exits 0 after the download. The Robot process does not grow with the file. |
| Repeat with a bucket with Object Lock and the sample policy | One locked object for each with the expected date |
| Copy one file back to the local `evidence` folder after its upload and run another job | Both services refuse to replace it, and the folder is empty at the end |
| Block the storage in the firewall for one job and allow it for the next one | The first job keeps its result and logs `SUPER-D059`. The next job sends the file. |
| Attach a file whose upload takes longer than `EvidenceSeconds` and keep the next job running for longer than that | The step logs `SUPER-D059`, and the next job sends the file |
| Attach a file on Windows with the virus scanner of the machine turned on | No `SUPER-D059`, and the folder is empty at the end |
| Stop a job from Orchestrator during an upload | The copy waits, and the next job sends it |
| Open both activities in Studio 2024.10, 2025.10 and 2026.10. Add two rows to **Inputs**, save and reopen. | Icons, labels, tooltips, rows and bindings survive. A name with a space shows an error. |
| Seal a String, Int32, Decimal and Boolean value and compare each hash with **Hash for Join** | The hashes are equal |

## Verify the access report on live systems

None of these checks has been run. The automated tests use the [sample](../samples/access-report/README.md), exports written
by hand after the documentation of Azure and Splunk, and a simulated Orchestrator. Use a test tenant and note
the product versions.

| Check | Expected result | Status |
| --- | --- | --- |
| Run `super access grants` against Automation Cloud, Automation Suite and standalone with the [three read scopes](access-report.md#collect-the-grants) | Exit code 0. Folders, accounts, inherited roles and asset names match Orchestrator, and the file has no value. | Unverified |
| Compare the type of a robot account, a user, a group and an external application in the file with Orchestrator | `DirectoryRobot`, `DirectoryUser`, `DirectoryGroup` and `DirectoryExternalApplication`. Note any other name. If the answer has no `Type`, the file has `Unknown` and the exit code is 3. | Unverified |
| Create a group with the name of a robot account in the same folder | Note whether Orchestrator allows it. The report then marks the access of both as `possibly-used`. | Unverified |
| Add an asset with a value for one robot account and no shared value | The asset lists only this account. Note whether Orchestrator accepts the request without the values. | Unverified |
| Remove Assets.View in one folder and Users.View in another | Exit code 3. `unread` names the list of each folder. | Unverified |
| Remove the identity from a folder | The folder is missing from the file without a message | Unverified |
| Run the [security events sample](../samples/security-events/README.md) as a robot account, then create the report from its file and the grants | The credential is `used` in its folder. Note the user name in the events and whether it needs a mapping. | Unverified |
| Export the same events from Log Analytics as CSV in the portal, with `az monitor log-analytics query` and from the query API | All three give the report of the original file. Note the header and the format of the times. | Unverified |
| Export more than 100 MiB of records from the Azure portal and with `az` | Note how each of them shows that the result was cut. The report cannot see it. | Unverified |
| Read an asset from another folder with **Get Asset**, once with and once without `FolderPath` in the activity rules | `used` with the rule. `possibly-used` without it. | Unverified |
| Export the same events from Splunk as CSV and as JSON from Splunk Web and the export endpoint | All give the report of the original file | Unverified |
| Import `entitlements.csv` into the identity governance tool that you use | Note the settings that it needs | Unverified |
## Verify AI usage against UiPath's report

**Needs a live check. Nothing below has been run.** Use a test tenant with units for GenAI Activities and synthetic text.
The [guide](ai-usage.md#compare-with-uipaths-report) explains the steps in detail.

1. **Counting.** Publish a process with Super Initialize, three GenAI activities and
   [Get AI Usage Summary](../src/Super.Governance.Activities/Documentation/activities/GetAiUsageSummary.md). Expect 3 calls in the group
   `uipath-uipath-airdk` and 3 `AIU` or 0.6 `PLTU`. If there is no group, record the type of the activity and the form of
   its `Configuration`, without its content.
2. **Other activities.** Add **HTTP Request** to a listed host, **Extract Document Data** with a one-page file and
   **Run Job** for a process in `agents`. Expect one call each.
3. **Budget.** Run the [sample](../samples/ai-budget/README.md) with a budget of 2 calls. Expect one `SUPER-D032` line, one
   `ai.budget` event and `run.ai.budget_used_up` on the job span. Set the operator's limit in the machine file and
   confirm that a higher project budget has no effect. Call the AI step from a coded workflow that starts another coded workflow
   and from an Invoke Workflow File that is not isolated. All calls must count towards one `job` budget. Repeat with
   **Isolated** on. The child then has a total of its own. With the same budget of 2 calls run **Call MCP Tool** three times. Expect
   `AiBudgetExceededException` at the third, one `blocked` record and two calls in the log of the server.
4. **Process budget.** Run two jobs of one process at the same time on one Robot account. Compare the total with the sum of
   both jobs. Check the folder permissions. Repeat with a second account and confirm that it has its own total.
5. **Suspended job.** Suspend a job after its first call and resume it on another Robot. The job budget must continue,
   and the job must not send a second `ai.budget` event.
6. **UiPath's report.** Run the process of step 1 ten times on a day in UTC on which nobody uses it in Studio. After at least 12 hours fetch
   the consumption by process and compare it.

| Date | Process | Package version | Super: jobs, calls, units | UiPath: runs, quantity, unit | Difference explained |
| --- | --- | --- | --- | --- | --- |
| Open | Open | Open | Open | Open | Open |

## Verify the event log on a licensed test Robot

The Windows jobs of CI register the [event log](event-log.md) with the script on Windows Server 2025, write
events through the forwarder and read them back. They also check a full log, a missing registration, a user
without administrator rights and an ETW session. The Robot is a stand-in there. None of the checks in the
table has been run. Issue [#254](https://github.com/marius-bughiu/super-activities/issues/254) tracks the
collection with Azure Monitor Agent, Defender, Splunk and Windows Event Forwarding.

| Check | Expected result |
| --- | --- |
| Run the script on Windows 11, on Windows Server 2019 and 2022 and on Server Core | It ends with `is ready`. Event 1 has its text in Event Viewer. |
| Run a job unattended and one attended, each as a user without administrator rights | Events 100 and 101 with the job key, process version, machine and user of the job in Orchestrator. **Delivered** is true. |
| End one job with an unhandled exception, one with **Terminate Workflow**, one with **Stop** and one with **Kill** in Orchestrator | The first two end with event 102 or 103. Note the last event of the other two and the state of all four in Orchestrator. A killed job can lack an end event. |
| Compare the executor PID and creation time of an event with `Get-CimInstance Win32_Process` during the job | They belong to the process that runs the workflow. Note its name. |
| Start a program with Start Process and compare its parent process with the event | The parent is the executor of the event. Note other activities for which it is not. |
| Run a job on a machine without the log | The job succeeds. The Robot log has one line that names the script. |
| Run several jobs at once and suspend and resume a long-running process | Each event has the job key of its own job. After the resume the executor has another PID and creation time. |
| Turn on standard output in the UiPath Docker image and run a job | Note whether `docker logs` shows the lines and whether the Robot still works as before. |

To repeat the CI checks on another version of Windows, use a disposable machine without the log. Finish the
[build steps](../CONTRIBUTING.md#build-and-test), open Windows PowerShell as an administrator and run these
commands. The tests remove the log at the end.

```powershell
$env:SUPER_TEST_EVENT_LOG = '1'
dotnet test tests/Super.Siem.Activities.Tests -c Release -f net10.0 --no-build --filter FullyQualifiedName~EventLogTests
Remove-Item Env:SUPER_TEST_EVENT_LOG
```
## Verify the business calendar on a licensed test Robot

None of these checks has been run. The automated tests run in process on Windows and Linux and
expect the same fixed results on both. Use the [sample](../samples/sla-deadline/README.md) and
record the Robot build, the project target and the operating system with each result.

| Check | Expected result |
| --- | --- |
| Run the sample on a Windows Robot and on a Linux Robot, with each of its holiday files | The three deadlines in the sample's table, equal on both systems |
| Replace `Europe/Berlin` with `W. Europe Standard Time` and repeat | The same deadlines |
| Run the sample with `DateTime.Now` on a Robot outside the German time zone | The deadline for the current time in Berlin |
| Pass the calendar to another workflow with **Invoke Workflow File**, once with **Isolated** | The same deadline without **Isolated**. Note whether an isolated workflow accepts the calendar. |
| Suspend a long-running process between **Create Business Calendar** and **Calculate SLA Deadline** and resume it | The same deadline after the resume |
| Request [one Orchestrator calendar](business-calendar.md#an-orchestrator-calendar) with the account of the Robot | Status 200 and the non-working days of that calendar. Note the role and the permission it needs. |
| Download an official list with **HTTP Request** and pass its text to **Holiday text** | The same holidays as with the saved file |
| Compare **Get Next Cron Occurrence** with the next runs that Orchestrator shows for a trigger in the same time zone | The same times, also in a week with a clock change |
| Open the eight designers in Studio 2024.10, 2025.10 and 2026.10. Create a variable from the **Calendar** output and bind it to the other activities. | Icons, labels and tooltips are visible. The variable has the type `BusinessCalendar`. All values survive saving and reopening. |

## Verify trace context

**Every check below is unverified.** The automated tests of [trace context](trace-context.md) use a workflow
host, a local HTTP server and queue content that a test stores as JSON. Use a test collector, synthetic data
and the [sample](../samples/trace-context/README.md). Record the Robot build and the way each job was started.

1. **Job variable.** With Robot 25.10 or later, enter a valid `TRACEPARENT` and `TRACESTATE` in the
   **Environment Configuration** of one job. The job span must be below that parent. Start a second job of the
   same process without the variables on the same machine, also with an executor that stays open. It must not
   have the first job's trace. Repeat in the foreground, in the background, attended and on a serverless robot.
2. **API.** Start a job through the Orchestrator API with the field `EnvironmentVariables` in the start
   information and compare with step 1. Super's documentation names no supported field until this works.
3. **Arguments.** Start a job with `in_TraceParent` as an input argument from Orchestrator, from the API and
   with **Run Job** and **Start Job** after **Inject Trace Context**. Repeat with Robot 24.10. The job span
   must be below the caller's span.
4. **Queue.** Replace the marked steps of the sample with **Add Queue Item** and **Get Transaction Item**.
   Compare both traces with the README. Check that the item shows the added entries, and record the
   result for a queue with a JSON schema. Set **Additional events** to none and repeat with a failed item and
   with parallel items. Add a `tracestate` with `[` or a double quote by hand and record whether the step fails.
5. **Invoked workflow.** Put Link Trace From Item into a workflow that **Invoke Workflow File** runs, isolated and
   not isolated, as in the REFramework. Record which span gets the link.
6. **Platform variables.** List the names of the variables that begin with `TRACE` or `UIPATH_` in an RPA
   executor on Robot 24.10 and 2026.10, started by a user, a trigger, Maestro and an agent. Record
   whether one holds a trace context. Do not record values.
7. **HTTP.** Call a test service with **HTTP Request** and the injected headers. Record whether the activity
   accepts the dictionary and which `traceparent` arrives.
8. **Suspended job.** Suspend and resume a job, once with a `TRACEPARENT` variable and once without. Both parts must
   have the same trace ID. Continue with the [checks across executors](#coverage-across-executors).
9. **Studio.** In 2024.10, 2025.10 and 2026.10 add the three activities to a Visual Basic and a C# project. Bind
   **Target** to a `Dictionary(Of String, Object)` and a `Dictionary(Of String, String)`. Check that
   Studio accepts both without a cast. Save, reopen and check the icons, tooltips, the **Keys** list and
   **Trace ID from job key** in Project Settings.
10. **Analyzer.** Add **Add Queue Item** and **Run Job** with and without **Inject Trace Context** on the same dictionary
    variable, with **Keys** set to **Message** for the item and **Job arguments** for the job. SUPER-008 must report only
    the ones without it. Then swap the two values of **Keys**. The rule must report all of them.

## Coverage across executors

**Every check below is unverified on a Robot.** The automated tests cover the same behavior with
`WorkflowApplication`, `WorkflowInvoker`, a persistence store and separate .NET processes. They cannot show which
process and which workflow instance a Robot uses.

| Pattern | Verified without a Robot | Open on a Robot |
| --- | --- | --- |
| Resume after a suspension | A new process loads the saved state, attaches before the bookmark resumes, keeps the trace and links the parts | Whether UiPath's host uses the same persistence events, how much time it allows and whether the job key stays |
| Invoke Workflow File, not isolated | Nothing | Whether the file has its own workflow instance |
| Invoke Workflow File, isolated | A child process attaches from `in_TraceParent` given as JSON | Whether the argument arrives and which project settings apply |
| Start Job and Run Job | The same child process test | Whether the argument arrives |
| Run Parallel Process | The same child process test | Whether the argument arrives and which job key the child has |

Use Robot 24.10 and 2026.10, a test collector, synthetic data and the
[child workflow sample](../samples/child-workflow/README.md). Install `M.Super.OpenTelemetry.Activities` and set
**Volume policy** to `{"successPercent":100,"exclude":[]}`. Record the Robot build, the startup lines, the job key
and the trace with each result. Do not record values of variables.

1. **Resume.** Create a long-running process with **Super Initialize**, **Track Event**, **Wait for Form Task and
   Resume** or **Resume After Delay**, and one more step. Run it as an unattended job and turn off
   [the setting that keeps the machine](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/working-with-long-running-workflows).
   Expect one startup line with `binding=initial`, one with `binding=reload` after the resume, and two job spans in one trace.
   The first has `run.segment` 1 and `run.suspended`. The second has `run.segment` 2, `run.outcome` and a link to the first.
   Compute both span IDs with the [formula](workflow-attachment.md#segments) and compare. Record the job key of both parts.
   Repeat with two suspensions, on a second Robot, with a stopped collector and with a failing step after the
   resume. With the stopped collector the job must keep its result. Compare how long the suspension takes with and
   without Super.
2. **Invoke Workflow File, not isolated.** Call `Child.xaml` from `Main.xaml` without a value for `in_TraceParent`.
   Record whether its steps appear and below which span. Then pass the value. If a second job span with
   `binding=automatic` appears, the file has its own instance. Record whether any step appears twice. Repeat with Super
   Initialize in both files. Then update the coverage statement in the [README](../README.md#limitations-and-support-matrix).
3. **Invoke Workflow File, isolated.** Turn on **Isolated** and pass the value. Expect `binding=automatic`, the trace ID of the
   caller and the tree in the sample's README. Clear the value and expect no events from the child. Set **Automatic attach**
   to `Always` and expect a trace, then to `Never` and pass the value again and expect none. Set `TRACEPARENT` in the
   **Environment Configuration** of the job and record whether the child process has a variable with this name.
4. **Start Job.** Add **Super Initialize** as the first step of a copy of `Child.xaml` and publish it as its own process.
   Without that step the analyzer must report SUPER-001. Start it with **Run Job** and with **Start Job** after
   **Inject Trace Context** with **Job arguments**, on the same and on another machine. Expect the caller's trace ID, a job
   span below the caller's, `binding=initial` and the job key of the new job on its resource. Repeat with `TRACEPARENT` in the
   job's **Environment Configuration** and no argument. Then lower SUPER-001 for this test project and publish the
   unchanged `Child.xaml`. With the argument expect `binding=automatic`. With only the variable it must send nothing.
5. **Run Parallel Process.** On an attended Robot start both processes of the check before with **Run Parallel Process** and pass the
   argument. End the parent first in one run. Expect the caller's trace ID in both cases. Record the
   job key that the child reports and whether `IRunningJobInformation.IsChildExecutor` is true.

## Check capture levels

**Every check below is unverified.** The automated tests of [capture levels](capture-level.md) use a workflow
host with a Robot API double. Use a workflow with **Super Initialize**, one step before a **Set Capture Level**
scope with level `Off`, one step in it and one after it. Turn on the [flight recorder](flight-recorder.md) and end
with a failure. Use Robot 24.10 and 2026.10. Record the Robot and Studio build with each result.

1. **Scope.** Expect the first and the last step in the recording and not the step in the scope. Repeat with a
   handled failure in the scope and with a scope in each branch of a Parallel.
2. **Child files.** Put **Invoke Workflow File** in the scope, isolated and not isolated. Record whether the steps
   of the child use the level of the scope. An isolated child is expected to start without it.
3. **Process override.** With Robot 2025.10 or later set `SUPER_EXTENSIONS_CAPTURE_LEVEL=Span` in the
   **Environment Configuration** of the process and run the same package version. Expect all three steps. Then set
   `Off` for one job and record which value wins. Remove both and expect the first result again. Repeat
   with an attended job, which can use an executor that started before the change.
4. **Asset.** Use `asset:CaptureLevel` in the project settings with a changed asset value between two jobs. Then remove
   the asset. Expect one warning with `SUPER-D013` and an unchanged job result.
5. **Machine limit.** Set `Super.Extensions.CaptureLevelLimit` to `Errors` in the [machine file](machine-configuration.md).
   Expect only the failed step, even with an override of `Span`. Then use an unknown level and expect no recording and
   the behavior of the configured attach failure policy.
6. **Robot log.** At Verbose level compare the entries of a job with and without the scope. Except for times, IDs and the
   entries of the scope activity itself, they must be equal.
7. **Studio.** In 2024.10, 2025.10 and 2026.10 drop the scope, add steps to its body, choose each **Level**, save and
   reopen. Check the icon, both tooltips and **Capture level override** in Project Settings.

## Verify secret masking

**Every check below is unverified.** The tests of [secret masking](secret-masking.md) use stand-ins with the type names of
the UiPath activities. Use a test tenant with a Credential asset, a Secret asset and a Text asset with values made for this
test. Turn argument capture on, and send telemetry to a test destination.

1. **Outputs.** Read each asset with **Get Credential**, **Get Secret**, **Get Username/Password** and **Get Asset**. Join the value into
   the message of a later **Log Message**. Record the names and types of the outputs with the package version. Expect
   `[redacted:secret]` for all of them except the Text asset.
2. **Failure.** Throw an exception whose message contains the password. Look for the value in every destination, in the
   recording and in the job log. The UiPath log can contain it.
3. **Warning.** Expect `SUPER-D053` with the argument and the activity and without the value.
4. **Child files.** Read the credential in a file that **Invoke Workflow File** calls, isolated and not isolated, and return
   it. Record whether the caller masks it.

## Check the run summary

**Every check below is unverified.** The automated tests of the [run summary](run-summary.md) use a workflow host with a
Robot API double and stand-ins for the UiPath activities. Use Robot 24.10 and 2026.10 with a test destination in
Application Insights or an OpenTelemetry collector. Record the Robot and Studio build with each result.

1. **Counts.** Run the [sample](../samples/run-summary/README.md) with the volume policy
   `{"successPercent":100,"exclude":[]}`. Expect one `job.summary` record. Compare `closed`, `faulted` and `canceled`
   with the activity events by state. Repeat with `{"successPercent":0,"slowest":0}` and expect the same counts.
2. **Transactions.** Process one test queue item for each result with the REFramework: successful, business exception and
   application exception. Expect 1 in `successful`, `failedBusiness` and `failedApplication`. With System activities
   25.10 or later bind **Status** to a variable and expect `unknown`.
3. **Retries.** Let a UiPath **Retry Scope** fail twice and then succeed. Expect `retried` to be 2.
4. **Health.** Use two destinations and block one of them in the firewall. Compare `failed` and `dropped` in the record at
   the other one with the **Super run summary** in the Robot log. The end of the job must take one drain timeout of the
   blocked destination and not two.
5. **Suspended job.** Suspend and resume a job with a persistence activity.
   Expect two records with the segments 1 and 2. Only the first has `suspended` set to `true`.
6. **Coded workflow.** Run the [coded sample](../samples/coded-workflow/README.md) and compare the steps with the record.
7. **Studio.** In 2024.10, 2025.10 and 2026.10 add **Get Run Summary**, bind the four outputs, save and reopen. Check the
   icon, the note and the tooltips.

## Verify coded workflows

**Every check below is unverified.** The [adapter](coded-workflows.md) has only run in a test process with
UiPath's packages and a Robot double. Use the [sample](../samples/coded-workflow/README.md) on Studio and
Robot 24.10 and 2026.10 with synthetic data. Record the Studio and Robot build, the resolved
`UiPath.CodedWorkflows` version and the project type with each result.

1. **Compile.** Create a Windows and a Cross-platform project and add the two files. Validate and publish.
   Record any missing reference, first of all for `IExecutorRuntime`. Create a coded test case and
   confirm that the adapter applies to it too.
2. **Attach.** Run the sample from Studio and from Orchestrator. Expect one startup line with `path=Code`,
   the installed extensions in the inventory and settings from Project Settings. Confirm the job ID on the events.
3. **Result.** Compare the events with the sample's README. Repeat with the failing input. The job must fail
   with the original exception, and the run must be Faulted.
4. **Asynchronous code.** Change `Execute` to `async Task<decimal>` with an awaited step. Confirm that all steps
   appear below the right parent. Call a second asynchronous coded workflow from a step of the first and
   confirm that each run has its own steps. Run two coded workflows in parallel in one job and check that
   their steps do not mix. If steps are missing, repeat with the `SuperRun` property of the adapter.
5. **Services.** Call `system.CopyFile` and one UI Automation service, inside and outside a step. Record whether
   Super receives anything for the activity itself, with Super Initialize in a calling XAML workflow and without it.
6. **Calls.** Call a coded workflow from XAML with **Invoke Workflow File** and a XAML workflow with Super Initialize from
   code. Expect one run each, with the same trace ID.
7. **Stop.** Stop a job from Orchestrator during a step and kill another one. Record whether `After` runs,
   its exception and the outcome of the run.
8. **Persistence.** With 2026.10 run a `PersistentCodedWorkflow` in the same project. Confirm that Studio accepts
   the project and record whether `Before` and `After` run.
9. **UiPath tracing.** On Robot 2026.10 turn activity tracing on and record what the platform reports for the
   coded workflow. Confirm that it does not change the events of Super.

## Verify the agent guard

**Every check below is unverified.** The tests of [super guard](agent-guard.md) use payloads from the documentation of
each agent. No agent has run it. Use a test tenant, synthetic data and an identity without rights in production. Record the
version of the agent, its operating system and the `super` version with each result.

1. **Install.** Merge the [template](../samples/agent-guard/README.md) of the agent and confirm that it lists the hook. In Codex, trust
   it with `/hooks`.
2. **Decisions.** Ask the agent to run `uip --version`, `uip rpa analyze`, `uip rpa publish`, `uip rpa obliterate` and
   `cd . && uip rpa publish`. Expect allow, allow, ask, deny and ask. Codex and Gemini CLI must deny instead of asking. Answer
   no to each question. In Claude Code also run `uip rpa publish` with the Monitor tool and as an inserted command of a test skill.
   Expect ask and deny.
3. **Payload.** Confirm one audit record for each `uip` command, with the session and the folder of the agent.
4. **Modes.** Repeat `uip rpa publish` in the mode that skips questions, and in autopilot of Copilot CLI. Commit the Copilot template to
   a test repository, install `super` in the setup steps and repeat it in the cloud agent. Record whether the command stops.
5. **Failure.** Rename `super` and repeat `uip rpa publish`. The command must not run. Then replace `super` with a program that
   waits longer than the timeout and record what happens.
6. **Windows.** Repeat steps 2 and 5 on Windows with PowerShell, and with Git Bash where the agent supports it.
7. **Antigravity.** Repeat step 2 in the App, the CLI, the IDE and one IDE extension. Then choose "Always Allow" for a `uip` command and
   repeat it. Expect a question again. Record the oldest version that knows `force_ask`.
8. **Command table.** Confirm that the CI step that compares the table with the installed `uip` help passes, and that it reports a
   command that you remove from the table.

## Verify the workflow comparison

**Every check below is unverified.** The tests of [super diff and super digest](diff.md) use files of this repository and synthetic ones.
No Studio wrote or opened them for these tests. Use a test repository and a project without real data. Record the Studio
build and the `super` version with each result.

1. **Layout.** In each of Studio 2024.10, 2025.10 and 2026.10, open a workflow with a Sequence, a Flowchart and a State Machine and commit
   it. Move and collapse some boxes, save and run `super diff HEAD .`. Expect exit code 0 and one file that differs only in layout.
2. **One edit.** Change the expression of one Assign, save and compare again. Expect this one change with its display name and `IdRef`.
   Then rename an argument in the **Arguments** panel, drag one activity to another place, and copy and paste another one.
   Expect one entry for each, apart from the expressions that Studio adapted to the new name. Drag an activity to another branch of an
   **Else If** and expect it as moved.
3. **Other values.** Change a type, an import and an annotation. Upgrade an activity package and open the project again. Record every
   entry that shows no change for the user.
4. **Object Repository.** Commit a project with an application, two screens and some elements. Change one selector, take a new picture of another
   element, rename one element and move one between the screens. Expect the selector, the name and the place, but no entry for the picture.
5. **Digest.** Create a project from the UiPath REFramework template and run `super digest` for its `Main.xaml`. Record the size
   and compare it with the [budget](digest.md#size).
6. **Comment.** Add the [action](../.github/actions/super-diff/README.md) to the test repository. Open a pull request, push a second commit and check that
   there is one comment with the new report. Check its links, names and code on GitHub.
7. **Fork.** Open a pull request from a fork. Expect no comment and the report in the job summary. Do the same with a job without
   `pull-requests: write`, and expect a warning too.
8. **OneDrive.** On Windows put a project into a synchronized OneDrive folder and choose **Free up space** for one workflow. Run
   `super verify`, `super scan`, `super digest` and SUPER-SEC-002 in Studio. Each one must read the workflow and the configuration files.
   No test has a real file of OneDrive.

## Verify the security review pack

None of these checks has been run. The [security review pack](security/README.md) was written from the source code, the
automated tests and public documentation. Use test Robots, a test resource in Application Insights and synthetic values.
Record the Robot build, the operating system and the package versions with each result.

| Check | Expected result |
| --- | --- |
| Record the outgoing traffic of a job on Windows. Use a regional connection string, then only an instrumentation key, then both Entra modes. | Only the destinations on the [App Insights page](security/M.Super.AppInsights.Activities.md#destinations) and the [certificate requests](security/README.md#data-flow) of Windows and .NET |
| Set both variables from [SUPER-H012](security/host-hardening.md#super-h012), restart the Robot Service and record again | No request to the hosts for usage statistics and none for VM metadata |
| Read the received events in the test resource | Only the [fields on the page](security/M.Super.AppInsights.Activities.md#data). The machine name is there, unless the redaction policy hides it. |
| Use the [example NuGet.config](security/NuGet.example.config) on Robot 2025.10 and 2026.10 and delete the installed packages. Run a process that you signed and a copy without a signature. | The signed process runs. The other one does not start, and the Robot log names the signature. |
| Remove the entry for `nuget.org`, then the two entries for UiPath | The packages of the process no longer install |
| Repeat the last two checks on a Linux Robot, with and without `DOTNET_NUGET_SIGNATURE_VERIFICATION=true` | Note whether the Robot checks signatures |
| Update Robot 2026.10 with and without **Enforce signed execution** | The mode stays `require` only with it. Note what happens to the entry for `nuget.org`. |
| Add `<owners>` and package source mapping to the file | Note whether the Robot follows them |
| On a new Windows Robot, record the output of `icacls C:\ProgramData`. Create the folder from [SUPER-H010](security/host-hardening.md#super-h010) with a settings file and run a job. Then delete only the file and run another one. | The first job uses the settings and the second one runs without them. Super attaches in both. A standard account can neither change the file nor add one to the folder. |
| On a Windows machine without this folder, create it with a `settings.json` as a standard user and run a job. Then follow the steps for an existing folder and use the commands from [SUPER-H010](security/host-hardening.md#super-h010). | The first job runs without extensions and logs `SUPER-D004`. After the change Super attaches again. |
| Turn on the recorder and failure snapshots in the machine file. Run a failing job whose project settings turn both off. | Both reports are written with the operator's values |
| Set the permissions from [SUPER-H003](security/host-hardening.md#super-h003), [SUPER-H004](security/host-hardening.md#super-h004) and [SUPER-H013](security/host-hardening.md#super-h013). Run a job in Service Mode and in User Mode. | The job runs and writes its files. Another standard account cannot change them. |

## Verify the guardrail kit

**Every check below is unverified.** The tests of the [guardrail kit](../samples/agent-guardrails/README.md) build a real Git repository and run
its scripts with a stand-in for `uip`. No service, agent or UiPath program has run them. Use a test repository, a test tenant and
synthetic data. Record the versions of `uip`, `super` and the agent with each result.

1. **GitHub.** Copy the kit into a test repository, use versions from your own feed and make both jobs required. Open a pull request with a commit of
   an agent. Expect a failure, then success after a person commits the review, then a failure after the next change. Repeat it with a commit of the Claude
   GitHub Action. Add a `nuget.config` with another feed to the root and confirm that the pull request waits for the team in `CODEOWNERS` and that the
   job still uses the pinned `super`.
2. **Azure Pipelines.** Repeat this with Azure Repos and a build validation policy, and with a repository on GitHub. Confirm that both
   `System.PullRequest` variables are set and that the target branch exists as `origin/<name>`.
3. **Analyzer.** Put a made-up password into the workflow and expect the rule `SUPER-SEC-001` in the log, but no password. Remove it and expect success with
   warnings. Confirm that `uip` works after `npm ci --ignore-scripts` and with `UIPATH_CLI_DISABLE_AUTOINSTALL=true`. Repeat with a Windows project on a
   Windows runner.
4. **Hook.** Commit from Git for Windows in PowerShell, Git Bash and Studio, and from macOS and Linux. Stage a change, change the file again and confirm that the
   hook checks the staged version. Repeat this with a rule in `checks/RuleConfig.json`. Record whether Studio shows the message of the hook.
5. **Line ends.** Commit a workflow that Studio saved on Windows. Compare the hash of the report on Windows and Linux.
6. **Agents.** Let Claude Code, Codex, Copilot, Cursor, Gemini CLI and Antigravity make one commit each with their default settings, and one with the
   rules in `AGENTS.md`. Compare the author and the trailers with [known-agents.json](../src/Super.Cli/Provenance/known-agents.json).
7. **Registry proxy and telemetry.** Install through a proxy for `@uipath/*` and confirm that no request goes to another registry. Watch the
   network with `UIPATH_TELEMETRY_DISABLED=1`, then with `UIPATH_AI_CONNECTION_STRING` for a test resource.
8. **Identity.** Sign in with an External Application for one environment and one scope. Confirm that a command for another environment fails.

## Verify the estate scan

**Every check below is unverified.** The tests of [super scan](scan.md) use synthetic projects and packages with the folders of public
packages from Studio 20.10 to 25.0. Use a test estate, record the Studio build and the `super` version, and keep the reports private.

1. **Projects.** In each of Studio 2024.10, 2025.10 and 2026.10, create a Windows and a cross-platform process, and a Windows - Legacy one where
   Studio still offers it. Set each Minimum Robot version that Studio lists and scan the folder. Compare compatibility, .NET and
   Minimum Robot version with Studio. Record whether `project.json` has `dotNetVersion`, and what `runtimeOptions.robotVersion` says.
2. **Packages.** Publish each project with and without **Include Sources** and scan the packages and the Orchestrator feed. Compare
   the .NET version and the dependencies with the project. Expect `unavailable` for the workflows of a compiled package.
   Publish a process with a test case and record whether its `project.json` still lists the test case. Expect the workflows to be scanned.
3. **Settings.** Change two Super settings in Project Settings and scan the project. Expect the two keys with the prefix `Super.` and the
   configuration that you changed.
4. **Analyzer.** On Windows and Linux, run `super scan <folder> --uip <path of uip>` for a project with one finding. Compare the
   findings and the version with a direct run of `uip rpa analyze`. Check that the project folder has no new file.
5. **Estate.** Scan a real estate from a folder, from `--repos` with https and ssh addresses, and from the tenant feed. Record the
   number of processes, the time, the memory and each entry under `problems`. Look for wrong hosts and secret findings.
   On Windows, check that no `super-scan-` folder is left in the temporary folder.
6. **Spreadsheet.** Open the CSV in Excel with **Data > From Text/CSV** and answer the questions in the
   [guide](scan.md#questions).

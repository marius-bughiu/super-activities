# Enforce Workflow Analyzer rules before publishing

Use the [sample ruleset](RuleConfig.json) to apply the same checks to every
UiPath project of a team. Two packages supply the rules. The second one brings the first along.

- `M.Super.Extensions` supplies SUPER-001 to SUPER-009. They check how a
  project uses Super.
- `M.Super.Governance.Activities` supplies the [security rules](security-rules.md)
  SUPER-SEC-001 to SUPER-SEC-008, SUPER-SUP-001 and SUPER-SUP-002. They look for exposed credentials,
  unsafe calls, unapproved package feeds and prerelease packages. SUPER-AI-003 to SUPER-AI-007 look for
  risky use of AI steps, coding agents and MCP servers.

Two errors in the sample protect different steps of Super coverage.
[ST-USG-027](https://docs.uipath.com/studio/standalone/latest/user-guide/st-usg-027)
requires the `M.Super.Extensions` dependency. That package supplies SUPER-001,
which checks the placement of **Super Initialize** in each XAML entry point.
If you only want the security rules, remove the ST-USG-027 entry and turn SUPER-001 to SUPER-009 off with
`"IsEnabled": false`. The security package depends on `M.Super.Extensions` for its [AI budgets](ai-usage.md), so
Studio finds both sets of rules, and SUPER-001 is an Error in a project without Super Initialize.
Install a version containing the rules you want to enforce. Listing a rule
in a policy does not install its implementation.

## Rules

Studio loads these nine rules from `M.Super.Extensions`. Policy severity
overrides the defaults below. Use **Analyze Project** to include checks
that need the whole project, including isolated targets.

| Rule | Default | What to check |
| --- | --- | --- |
| SUPER-001 | Error | Place Super Initialize first in each XAML entry point or test case. One [Load Configuration](configuration-activities.md) may precede it. See [placement examples](robot-compatibility.md#workflow-analyzer). |
| SUPER-002 | Warning | A workflow contains multiple initializers or calls one inside a loop. Keep a single call before the loop. |
| SUPER-003 | Warning | An isolated call lacks a verifiable first step, or a child job runs a separately deployed process. Review the target. |
| SUPER-004 | Warning | An entry point supports persistence or a workflow can suspend. Check that tracking restarts after resume. |
| SUPER-005 | Warning | Argument capture for Application Insights or OpenTelemetry is on without a visible allow-list, or the workflow contains private or credential activities while capture is on. |
| SUPER-006 | Warning | Project Settings contain a literal Super connection or credential. Replace it with an asset reference. |
| SUPER-007 | Info | A declared C# entry point runs outside XAML activity tracking. Add the [adapter](coded-workflows.md) once per project. |
| SUPER-008 | Info | A queue producer or job launcher lacks a visible trace context. Use **Inject Trace Context** or **Get Trace Context** here and **Link Trace From Item** in the performer. |
| SUPER-009 | Info | Two activities in one workflow have the same nonblank display name, including case. Choose distinct names for easier log searches. |

### What the analyzer can see

The checks inspect activity models and skip disabled **Comment Out**
subtrees. They do not execute expressions or decide which branches will run.

SUPER-001 accepts one **Load Configuration** from `M.Super.Config.Activities`
immediately before **Super Initialize** in the same entry Sequence. This also
applies to a Sequence in a Flowchart start step or the initial state's Entry.
Other activities, repeated loads and similarly named activities from other
assemblies cannot precede initialization. The loader runs before monitoring attaches.

SUPER-002 recognizes While, Do While, For Each, Parallel For Each, For Each
Row and Repeat Number of Times. Mutually exclusive initializers can still
trigger the warning. A cycle through Flowchart edges can repeat a step
without a loop activity.

For an [isolated Invoke Workflow File](https://docs.uipath.com/activities/other/latest/workflow/invoke-workflow-file),
SUPER-003 checks a literal path against the project's workflows using the
same first-step test as SUPER-001. Dynamic, missing and ambiguous targets
require review. The rule does not recognize a target that [attaches from its caller's trace
context](workflow-attachment.md#attach-without-super-initialize). Review such a warning by hand.
SUPER-001 makes no exception for a trace argument either, so each published entry point needs Super
Initialize. Ordinary in-process calls can share their caller's tracking. A process or job launch
always needs a separate check of the deployed version. The analyzer never opens the target by its
argument path.
On [long-running workflows](https://docs.uipath.com/studio/standalone/2024.10/user-guide/orchestration-process),
SUPER-004 checks the project's persistence flag on entry points and looks
for Persist, Resume After Delay and the Job, Queue Item, Form Task, External
Task and App Task activities that suspend execution.
It cannot verify attachment to a new host. Super attaches again after a resume, so no second Super
Initialize is needed. Check the result with a [suspended test job](robot-compatibility.md#coverage-across-executors).

SUPER-005 and SUPER-006 require the project settings reader from the same
Studio analyzer service. Hosts that provide only the analyzer model can
skip both. **Do not use a clean CLI report as evidence that settings are
safe.** Check [per-run configuration](configuration.md) separately. Neither
rule resolves assets, inspects environment values or prints a setting.
A nonempty [activity rule list](activity-rules.md) or `allowListOnly`
restricts capture. An asset-backed list cannot prove that restriction
during analysis. The check still flags recognized credential activities,
a literal `Private` flag and [Studio's `Private:` prefix](https://docs.uipath.com/studio/standalone/2026.10/user-guide/the-user-interface).
SUPER-006 checks the App Insights connection and client secret, OpenTelemetry
request headers and API key, Splunk token, secrets for Microsoft Sentinel and the audit trail, Orchestrator client secret and personal access token, proxy
password and redaction HMAC key. It accepts a nonempty `asset:Name` reference.
Review any previously saved literal, including copies in project history.

SUPER-008 recognizes a nonempty incoming `traceparent` or `in_TraceParent`
binding on known queue and job activities. It also accepts
[Inject Trace Context](trace-context.md#pass-the-context-on) in the same workflow
if its **Target** and the dictionary of the queue or job activity are the same
expression and its **Keys** fit, which is **Message** for a queue item and **Job arguments**
for a job. Other dictionary variables can trigger a reminder even when populated
at runtime. The rule cannot check the order of the steps, validate the
trace format or confirm that the child uses it. Member names such as
`Isolated` and `Workflow file name` were checked in English. A localized
or third-party designer can expose different names.

## Make the rules available

Studio loads custom rules from three places. SUPER-001 to SUPER-009 need the
first one, because they check a project that uses `M.Super.Extensions`.

| Source of the rules | Use it for | What to do |
| --- | --- | --- |
| Project dependency | A single project, and CI | Install the package in the project. The published process includes it. ST-USG-010 can report `M.Super.Governance.Activities` as [unused](security-rules.md#start-with-one-project). |
| Policy | All projects of a team, without a dependency in each one | Follow UiPath's steps to [deploy a rule package with a policy](https://docs.uipath.com/sdk/other/latest/developer-guide/building-workflow-analyzer-rules#at-global-level). Use a feed that Studio can read without credentials. |
| Rules folder | Machines without access to a feed | Copy `Super.Governance.Activities.dll`, `Super.Extensions.dll`, `Super.Extensions.Core.dll` and `Super.Extensions.Abstractions.dll` from `lib/net6.0` of their packages to a folder that only administrators can change. Enter it under **Location → Workflow Analyzer Rules Location** in the policy. UiPath advises against this way, because antivirus software can block the file. |

The class that registers the security rules uses nothing from the other packages, and a test loads it without them.
We have [not verified](robot-compatibility.md#security-rules-in-studio) in Studio that the last two ways work, and whether
Studio needs the other three files. A rules folder with them also has SUPER-001 to SUPER-009.

## Configure a Studio policy in Automation Ops

1. **Merge the rules.** Start with a copy of the team's full
   [Studio ruleset](https://docs.uipath.com/studio/standalone/2026.10/user-guide/governance).
   Merge the entries in [RuleConfig.json](RuleConfig.json) by `Id`. Preserve
   other rules and counters. For an existing ST-USG-027, append
   `M.Super.Extensions` to the comma-separated `RequiredPackages` value if
   missing. Keep any stricter package version constraint. The sample alone
   can disable other checks, including the UiPath rules ST-SEC-007 to ST-SEC-009.
   Store the merged file at a stable path all
   Studio clients can read and only policy maintainers can write.
   A `null` parameter keeps the default of the rule. Set `ErrorLevel` to
   `Error` for each [security rule](security-rules.md) that must block publishing.
   Use its `Suppressions` and other [parameters](security-rules.md#parameters) for
   approved exceptions.
2. **Choose the Studio profile.** In Automation Ops, open **Governance →
   Policies**. Duplicate the existing Studio policy or create a product
   policy using a template compatible with your Studio version. The
   [Upload option](https://docs.uipath.com/automation-ops/automation-cloud/latest/user-guide/create-a-governance-policy)
   expects a complete policy exported from Studio or Automation Ops. Use
   the rules file in the next step.
3. **Lock the settings.** On the [Workflow Analyzer tab](https://docs.uipath.com/automation-ops/automation-cloud/latest/user-guide/settings-for-studio-policies),
   choose **Referenced** and enter the full path in **Referenced Rules file**.
   Under **Design → Save and Publish**, select both settings to govern them.
   Set **Enforce Analyzer before Publish** to **Yes** and **Analyze RPA XAML
   Files Only** to **No** to include tests. Leave **Allow users to override**
   off for the analyzer and both design settings. Save the policy.
4. **Pilot the deployment.** [Deploy](https://docs.uipath.com/automation-ops/automation-cloud/latest/user-guide/deploy-governance-policies)
   to a test group first. If migrating from file-based governance, import
   existing policies before opening Deployment for the first time. UiPath
   warns that visiting that page can overwrite file-based governance.
   User assignments take precedence over group assignments, which take
   precedence over tenant assignments. Restart Studio. Verify the policy
   name and **Modern Governance** source under **Home → Help**.

## Verify the publish gate in Studio

Use a disposable process and an isolated publish destination. Restore the
dependencies after each package change. Run **Analyze Project**, then try
**Publish** with each version. Check the rule ID in the Errors panel.

| Project | Expected result |
| --- | --- |
| A plain sequence with Write Line and no Super dependency | ST-USG-027 blocks publishing. |
| Add `M.Super.Extensions` as a direct dependency, leaving the sequence unchanged | SUPER-001 blocks publishing. |
| Place an enabled Super Initialize before Write Line in each entry point | Both errors clear. With no other errors, publishing can proceed. |
| Install `M.Super.Governance.Activities`, set SUPER-SEC-001 to Error and enter a made-up password in the **Password** of an HTTP Request | SUPER-SEC-001 blocks publishing and does not show the password. |
| Add the workflow and the display name of that activity to **Suppressions** | The error clears. |

Repeat with a second entry point or test case missing initialization to
check that the policy covers the whole project. Cancel before uploading
if you only need to verify the gate.

## Enforce the rules in CI

Projects created outside Studio need their own check. Pin the [UiPath CLI
and RPA tool](../tools/robot-checks/package.json) to `1.208.0` and use a
Windows runner for Windows projects. The analyzer can load project
dependencies. Use trusted sources and keep raw reports private.
The CLI loads the security rules if the project depends on
`M.Super.Governance.Activities`. To keep that dependency out of the published
process, add it to a temporary copy of the project in the CI job. See the
[state of our own CLI check](robot-compatibility.md#security-rules-in-studio).

To test the sample in Bash, use a signed-out runner with the required
packages available. Run from a checkout containing `Orders/project.json`
and the sample. In production, point `--policy-file` at the merged ruleset.

```sh
set -eu
export UIPATH_CLI_DISABLE_VERSION_SYNC=1
report=$(mktemp)
printf 'Private analyzer report at %s\n' "$report"
uip rpa analyze "$PWD/Orders" --policy-file-type Studio \
  --policy-file "$PWD/docs/RuleConfig.json" --stop-on-rule-violation \
  --log-level info --output json > "$report"
```

Keep the [analyzer exit code](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-rpa-analyze)
as a required check. Without `--stop-on-rule-violation`, findings can return
exit code 0. With the flag, each failing example above should exit 1 with
`Code` equal to `AnalyzeRuleViolation` and the expected error in
`Data.Findings`. Treat restore or tool failures as failures of the check.
Warnings and informational findings alone allow the job to pass.

A signed-in tenant's published policy takes precedence over a requested
file. Repeat the negative tests under the identity used by CI. A successful
[SARIF conversion](sarif.md) only verifies the report. The CLI tests cannot
confirm that Studio has applied a policy or blocked publishing.

On a Windows machine with Studio, `UiPath.Studio.CommandLine.exe` runs the
same analysis with the same file. We have not checked this command yet.

```powershell
UiPath.Studio.CommandLine.exe analyze -p "C:\Orders\project.json" -c "C:\Policies\RuleConfig.json"
```

## Set rules for running jobs

The analyzer checks a project before it is published. A [signed policy](signed-policy.md) sets rules for the settings of
Super on the Robot, whatever the project says. Use both. Only the analyzer can enforce that a project has Super Initialize.

## Add a rule

[rules.json](rules.json) lists every rule ID with its package, scope, default
severity and guide. Change it together with the rule, the table in the guide and
[RuleConfig.json](RuleConfig.json). The [registry test](../tests/Super.AppInsights.Activities.Tests/RuleRegistryTests.cs)
compares all four with the rules that the packages register. It fails if two rules
share an ID, if an ID starts with a UiPath prefix, if its family is not reserved
and if a package is missing from the list of assemblies that it loads. A family
without rules is reserved for planned work.

For a security rule, add an unsafe and a safe example to the
[VB and C# fixtures](../tests/Super.Governance.Activities.Tests/Fixtures) and to the
[workflows that the UiPath CLI analyzes](../tools/robot-checks/rules). Never put a matched value into
a message. [Measure the false positives](security-rules.md#results-on-public-samples) again.

UiPath documents rules with the prefixes ST, UI, UX, SY, TA, XL and MA. Its packages
contain more: WB in WebAPI 1.21.1 and 2.5.3, and RT, HA and PT in UI Automation
24.10.20 and 26.10.11. UiPath can add others, so check before you reserve a family.

Compile the [analyzer helpers](../src/Shared/Analyzer) and [Placement.cs](../src/Shared/Placement.cs)
into a package with rules and reference the host-supplied Studio API privately. The
helpers walk enabled activities once and read model members without evaluating
expressions. [SecretScanner.cs](../src/Shared/Secrets/SecretScanner.cs) decides whether
text is a credential. [Add a new credential format](redaction-policy.md#build-an-extension) to
[SecretFormats.cs](../src/Shared/Secrets/SecretFormats.cs), which redaction uses for every exported value.
[Expression.cs](../src/Shared/Secrets/Expression.cs) reads the texts in VB and C#. [super diff](diff.md) hides credentials
with it, and [super scan](scan.md) also uses the readers for configuration files and workbooks in the same folder.
Run the Governance and the CLI tests after a change.

`M.Super.Governance.Activities` compiles these files too. It depends on `M.Super.Extensions`
for [AI usage and budgets](ai-usage.md). None of its rules needs the settings or the runtime of
that package. A rule that reads Super settings, such as SUPER-005, belongs in `M.Super.Extensions`.

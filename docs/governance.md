# Enforce Super coverage before publishing

Use the [shared Workflow Analyzer rules](RuleConfig.json) for teams that
require Super in their UiPath projects. Two errors protect different steps.
[ST-USG-027](https://docs.uipath.com/studio/standalone/latest/user-guide/st-usg-027)
requires the `M.Super.Extensions` dependency. That package supplies SUPER-001,
which checks the placement of **Super Initialize** in each XAML entry point.
Install a version containing the rules you want to enforce. Listing a rule
in a policy does not install its implementation.

## Rules

Studio loads the nine rules from `M.Super.Extensions`. Policy severity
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
require review. Ordinary in-process calls can share their caller's
tracking. A process or job launch always needs a separate check of the
deployed version. The analyzer never opens the target by its argument path.
On [long-running workflows](https://docs.uipath.com/studio/standalone/2024.10/user-guide/orchestration-process),
SUPER-004 checks the project's persistence flag on entry points and looks
for Persist, Resume After Delay and the Job, Queue Item, Form Task, External
Task and App Task activities that suspend execution.
It cannot verify attachment to a new host.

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
request headers, Orchestrator client secret and personal access token, proxy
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

For new extension packages in this repository, link
[AnalyzerModels.cs](../src/Shared/Analyzer/AnalyzerModels.cs) and
[Placement.cs](../src/Shared/Placement.cs) with the host-supplied Studio
API. The shared helpers walk enabled activities once and read model
members without evaluating expressions.

## Configure a Studio policy in Automation Ops

1. **Merge the rules.** Start with a copy of the team's full
   [Studio ruleset](https://docs.uipath.com/studio/standalone/2026.10/user-guide/governance).
   Merge the entries in [RuleConfig.json](RuleConfig.json) by `Id`. Preserve
   other rules and counters. For an existing ST-USG-027, append
   `M.Super.Extensions` to the comma-separated `RequiredPackages` value if
   missing. Keep any stricter package version constraint. The sample alone
   can disable other checks. Store the merged file at a stable path all
   Studio clients can read and only policy maintainers can write.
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

Repeat with a second entry point or test case missing initialization to
check that the policy covers the whole project. Cancel before uploading
if you only need to verify the gate.

## Enforce the rules in CI

Projects created outside Studio need their own check. Pin the [UiPath CLI
and RPA tool](../tools/robot-checks/package.json) to `1.208.0` and use a
Windows runner for Windows projects. The analyzer can load project
dependencies. Use trusted sources and keep raw reports private.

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

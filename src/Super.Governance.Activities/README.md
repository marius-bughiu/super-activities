![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Governance.Activities

Find credentials and unsafe calls in a UiPath project before you publish it, and count and limit the AI calls of
each job. The package adds fifteen rules to Workflow Analyzer in Studio and in the UiPath CLI, and the activity
**Get AI Usage Summary**.

| Rule | Default | What it reports |
| --- | --- | --- |
| SUPER-AI-003 | Warning | Output of an AI step that becomes a command, a script or a SQL query without a check. |
| SUPER-AI-004 | Warning | Text from a mail, a document or a web page that an AI step receives without a guardrail. |
| SUPER-AI-005 | Warning | An MCP server without an exact version, or one that your policy does not list. |
| SUPER-AI-006 | Warning | A coding agent that starts without its permission checks and without a stated reason. |
| SUPER-AI-007 | Warning | An AI step in a loop that has no limit. |
| SUPER-SEC-001 | Warning | A credential written into a workflow. |
| SUPER-SEC-002 | Warning | A credential written into `project.json` or a configuration file. |
| SUPER-SEC-003 | Warning | An `http://` address, or a certificate check that is turned off. |
| SUPER-SEC-004 | Warning | A SQL query that joins values into its text while **Parameters** is empty. |
| SUPER-SEC-005 | Info | A command, script or program path that is built at run time. |
| SUPER-SEC-006 | Warning | A credential written to a log. |
| SUPER-SEC-007 | Info | A credential activity that is not marked **Private**. |
| SUPER-SEC-008 | Info | A protected credential converted to plain text. |
| SUPER-SUP-001 | Warning | A package feed in `nuget.config` that your policy does not approve. |
| SUPER-SUP-002 | Warning | A prerelease dependency in a project that your policy marks as production. |

## Check a project

1. Install this package in a Windows or cross-platform project.
2. Run **Analyze Project**. A finding names the activity and the property, or the file and the
   key. It never shows the credential.
3. Replace a reported credential at its provider, because older package versions still hold it.
   Read the new one from an Orchestrator asset.
4. Approve an exception with the **Suppressions** parameter of the rule, for example
   `Tests/*` or `Main.xaml|Call test service`.

SUPER-SUP-001 and SUPER-SUP-002 report nothing until you set `ApprovedFeeds` and `ProductionProjects`.

The SUPER-AI rules know **Run Coding Agent** and the AI steps in the
[lists for AI usage](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) and need no Super Initialize. SUPER-AI-005 compares MCP servers with
your list once you set `AllowedMcpServers`.

To block publishing, set a rule to **Error** in an Automation Ops policy. The
[policy guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md)
has a sample ruleset and the command for CI.

## Count and limit AI calls

1. Place **Super Initialize** first in the entry workflow. It comes with this package.
2. Run the job. Super counts GenAI Activities, Document Understanding, known model activities, requests to
   known AI hosts and the calls that your workflow reports. Application Insights, OpenTelemetry, the security event
   files and your own sinks get the usage if they are installed and on.
3. To set a budget, enter `{"job": {"calls": 20}}` under **Project Settings → Super AI Usage → AI budget**.
4. Place **Get AI Usage Summary** with **Fail if a budget is used up** before each AI step. Super cannot stop
   such a step itself. The activities of M.Super.Mcp.Activities and **Run Coding Agent** check the budget on their own.

**The numbers are estimates by Super and not billing data.** Counting is on by default and there is no budget. An operator
can set a limit for all projects of a machine. The
[AI usage guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) explains the budgets, the unit costs, how to compare the numbers with UiPath's report
and the limits. Nothing of it has run on a Robot or against a tenant yet.

If you only want the rules, you need no Super Initialize. Then
[turn SUPER-001 off](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md) in your policy.

## Know the limits of the rules

A clean result does not prove that a project holds no credentials. The rules read one workflow
at a time, know the English property names and do not read coded workflows. The
[rule guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md)
explains every rule, its parameters, the recognized formats and the results on public UiPath samples.

The rules are not verified in Studio yet. See
[what was checked](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#security-rules-in-studio)
in Studio and with the UiPath CLI.

Studio can report this package as an unused dependency (ST-USG-010). Do not remove it,
because the rules leave with it.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Governance.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

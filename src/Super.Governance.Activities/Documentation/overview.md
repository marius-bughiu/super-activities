This package adds fifteen Workflow Analyzer rules. It also counts the AI calls of a job, limits them with a
budget and has an activity that reads the counts.

## AI usage

Place **Super Initialize** first in the entry workflow. Super then counts UiPath's GenAI Activities, Document Understanding,
known model activities, requests to known AI hosts and the calls that the workflow reports with **Write AI Audit Record**.
Application Insights, OpenTelemetry, the security event files and your own sinks get the usage if they are installed
and on. **The numbers are estimates and not billing data.**

Set a budget under **Project Settings → Super AI Usage → AI budget**, for example `{"job": {"calls": 20}}`. Place **Get AI
Usage Summary** with **Fail if a budget is used up** before each AI step. It throws `AiBudgetExceededException` once
the budget is used up. Super cannot stop an AI activity of UiPath itself. The activities of
M.Super.Mcp.Activities and **Run Coding Agent** check the budget on their own. The operator of the machine can set a lower limit.

See the [AI usage guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) for the measures, the lists and the comparison with UiPath's report.

## Workflow Analyzer rules

Studio and the UiPath
CLI load the rules from the installed package in Windows and cross-platform projects. The rules
read Visual Basic and C# workflows. They never change or run a project.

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

Run **Analyze Project** to include SUPER-SEC-002, SUPER-SUP-001 and SUPER-SUP-002, which read files. A finding names the place
and the kind of credential. It never shows the value.

Set the parameters in **Workflow Analyzer Settings** and enter text without quotes. `Suppressions` takes
workflows and activities, such as `Tests/*` or `Main.xaml|Call test service`. `AllowedHosts` approves
hosts for SUPER-SEC-003. `AllowedMcpServers` lists the MCP servers that SUPER-AI-005 accepts. `SensitiveNames` and `EntropyThreshold` tune how the rules recognize a credential. SUPER-SUP-001 reports
nothing until you list feeds in `ApprovedFeeds`, and SUPER-SUP-002 nothing until you name projects in `ProductionProjects`.

A clean result does not prove that a project holds no credentials. The rules read one workflow at a
time, know the English property names and do not read coded workflows. Studio can report this package
as an unused dependency (ST-USG-010) if no workflow contains an activity from it.

The rules are not verified in Studio yet. See
[what was checked](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#security-rules-in-studio)
in Studio and with the UiPath CLI.

See the [rule guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md)
for examples, limits and the policy for a whole team.

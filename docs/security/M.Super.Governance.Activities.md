# M.Super.Governance.Activities

[Security rules](../security-rules.md) for the Workflow Analyzer, and [usage and budgets of AI calls](../ai-usage.md) in a job.

## Destinations

None on its own. The package has no network code. AI records go to the sinks in the project, such as
[Application Insights](M.Super.AppInsights.Activities.md#records-from-other-packages). The addresses in the code only name a help
page on `github.com` and the format of a workbook, `purl.oclc.org`. The files `ai-activities.json` and `llm-hosts.json` in the
package list known activities and hosts, and Super contacts none of them.

## Data

- **The rules** run in Studio and in the UiPath command line. They read workflows, code files, workbooks and `project.json` of
  the project. A finding names the file, the activity and the kind of secret but not its value.
  The rules for AI steps also name variables, the option of a coding agent and the host of an MCP server.
- **The budgets** count AI calls, time, tokens and an estimated cost. The records `ai.usage` and `ai.budget` have these totals and the
  names of models and activities, never a prompt or an answer.

## Local files

None by default. With a `process` budget a file `super-ai-usage-<time>-<digits>.jsonl` holds the totals of the process for each day. See
[AI usage of a process](local-artifacts.md#ai-usage-of-a-process).

## Secrets

None. The rules look for secrets in the project and never report the value.

## Permissions

Read access to the project in Studio. For a `process` budget the account that runs the job writes to its own profile folder.

## Cryptography

SHA-256 for the file name of a process.

## When it fails

- A rule finds known patterns only. A project without findings can still contain a secret.
- When a [budget is used up](../ai-usage.md#when-a-budget-is-used-up) or cannot be read, the activities of
  [M.Super.Mcp.Activities](M.Super.Mcp.Activities.md), **Run Coding Agent** of
  [M.Super.CodingAgents.Activities](M.Super.CodingAgents.Activities.md) and **Get AI Usage Summary** with **Fail if a budget is used up**
  raise `AiBudgetExceededException`. **An AI activity of UiPath or another vendor still runs.**
- The operator's limit in `SUPER_GOVERNANCE_AI_BUDGET_LIMIT` or the machine file counts together with the project's. The lower one
  wins. **A budget is no protection against code in the job**, because the account can change the file, and code can call a model
  without Super.

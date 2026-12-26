Use these activities to give a task to Claude Code or the Codex CLI and to use the answer in the workflow. The program of the
agent must be on the machine, and it needs an account with its vendor. The package works in Windows and cross-platform
projects. Verification with a real agent, on a live Robot and in Studio is pending.

## Choose an activity

- [Coding Agent Scope](activities/CodingAgentScope.md) sets the agent, the folder, the access and the limits.
- [Run Coding Agent](activities/RunCodingAgent.md) sends one prompt and returns the answer. It works inside the scope.

## Permit changes

An agent can only read files by default. To let it change files, select **Edit files** in the scope and set **Most
access** in Project Settings to `EditFiles`. `Off` permits no agent at all. The [settings page](settings.md) has the key.

## Handle errors

| Exception in `Super.CodingAgents.Activities` | Meaning |
| --- | --- |
| `CodingAgentNotAllowedException` | The project or the operator does not permit this access. The agent did not start. |
| `CodingAgentTimeoutException` | The agent did not finish within **Timeout** and was stopped. |
| `CodingAgentFailedException` | The agent did not start or ended with an error. **Code** has the reason. **AgentMessage** has text of the agent, which is never in the log. |
| `CodingAgentOutputException` | There is no JSON answer although the step has an output schema. |
| `CodingAgentException` | A setting or an input is wrong, or there is no scope around the activity. All others derive from it. |

With M.Super.Governance.Activities in the project each run counts as an AI call. If the
[AI budget](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) of the job or the process is used up, the
activity throws `Super.Extensions.AiBudgetExceededException` and starts no agent.

The activities never log the prompt or the answer. The [online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/coding-agents.md)
explains access, limits, costs and audit records.

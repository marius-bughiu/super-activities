# Run a coding agent in a workflow

**M.Super.CodingAgents.Activities** gives a prompt to [Claude Code](https://code.claude.com/docs/en/overview) or the
[Codex CLI](https://learn.chatgpt.com/docs/non-interactive-mode) and returns the answer to the workflow. The agent works in one
folder on the robot, for example to sort log files, to explain a failed import or to repair a data file.

You install the agent and pay its vendor. **No real agent has run in our tests.** They use a program that stands in for it, and the command lines
follow the [documentation of the vendors](coding-agents-design.md#documentation-that-was-read). The [live checks](robot-compatibility.md#check-the-coding-agent-activities) are open.

## Choose the right tool

| You want to | Use |
| --- | --- |
| Ask a model a question without files | An LLM activity. It is faster and cheaper than an agent. |
| Run an agent that you write and publish yourself | A [UiPath coded agent](https://docs.uipath.com/agents/automation-cloud/latest/user-guide/about-coded-agents). It runs as a job of its own. |
| Let an agent work with files that the job already has on the robot | This package |
| Let an agent change files after a person has approved its plan | Not possible yet. [#42](https://github.com/marius-bughiu/super-activities/issues/42) plans it. |

## Ask an agent

1. Install the agent for the user of the robot. Claude Code needs `claude` and Codex needs `codex` in `PATH`. You can also enter the full path in **Program**.
2. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) and install the package.
3. Place **Super Initialize** first. The activities also work without it, but then runs leave no audit record and carry no trace.
4. Add **Coding Agent Scope**. Set **Agent**, **Working folder** and **API key**.
5. Put **Run Coding Agent** into the body and set **Prompt**.

Try the [sample](../samples/coding-agents/README.md).

The scope passes the key to Claude Code as `ANTHROPIC_API_KEY` and to Codex as `CODEX_API_KEY`. A subscription login of Claude Code does not work, because
the scope uses its [bare mode](https://code.claude.com/docs/en/headless#start-faster-with-bare-mode). For Amazon Bedrock, Google Cloud or Microsoft Foundry leave **API key** blank and set
the variables of Claude Code in the scope. Without a key, Codex uses the login that is saved for the user.

### Get a structured answer

Set **Output schema (JSON)** to a [JSON Schema](https://json-schema.org). **Structured output (JSON)** then has the answer. The agent gets the schema and
is responsible for following it. The step fails if there is no JSON answer. It does not check the JSON against the schema again. Use
[Validate JSON Schema](../src/Super.Json.Activities/Documentation/activities/ValidateJsonSchema.md) when it matters.

For Codex each object in the schema needs `"additionalProperties": false` and all its properties in `required`, as in the
[examples of OpenAI](https://developers.openai.com/api/docs/guides/structured-outputs).

### Continue a conversation

Select **Keep sessions** in the scope. The agent then saves its conversations, with what it read, in the profile of the user. Pass **Session ID** of
one run to **Continue session** of another one. The scope of that run needs **Keep sessions** too, because the agent also saves the continued
conversation. Without this option the agent is told to save nothing, and a step with **Continue session** fails.

The agent works in the folder of the current scope, also if the conversation began in another one.

## Know what the agent can do

| | Read only | Edit files |
| --- | --- | --- |
| **Claude Code** | Has only the tools Read, Glob and Grep. A read outside the working folder needs an approval, which nobody gives, so Claude Code refuses it. | Has Edit and Write too. It can change files in the working folder. |
| **Codex** | Can run commands in its read-only sandbox. It can read **every file of the robot account**, not only the working folder. | Can also write to the working folder and to temporary folders. Commands have no network. |

This table repeats what the vendors document. **The agent itself enforces these rules, not Super.** A prompt, or text in a file, can mislead an agent. For
untrusted files use a separate robot account or a separate machine.

- Claude Code gets no tool to run commands or to open web pages. Codex gets no web search and none
  of the [connectors](https://learn.chatgpt.com/docs/config-file/config-reference) of a ChatGPT account.
- There is no option to skip the checks of an agent.
- Settings in the working folder have no effect. Claude Code runs without the hooks, MCP servers, `CLAUDE.md` and `.claude/settings.json` of the
  folder. Codex runs without the `.codex` folder, rules and `AGENTS.md`. We have not checked whether Codex still reads
  [skills](agent-docs.md#skills) in `.agents/skills` of the folder. Claude Code still reads the settings of the user and of
  the administrator. An allow rule there can let it read more.
- A whole drive, the home folder of the user and each folder above it are refused as a working folder. A link or junction counts as the folder
  to which it leads. Other names of these folders, such as a network path or a path on a drive of `subst`, are not recognized.

### Permit changes

**Edit files** needs two decisions: the option in the scope, and **Project Settings → Coding Agents → Most access**.

| Most access | Effect |
| --- | --- |
| `Off` | No agent starts. |
| `ReadOnly` or blank | Agents can only read. A scope with **Edit files** throws `CodingAgentNotAllowedException`. |
| `EditFiles` | A scope can use **Edit files**. |

The key is `Super.CodingAgents.MaxAccess`. The operator of a machine can set `SUPER_CODING_AGENTS_MAX_ACCESS`, which wins over the project, or use an
[asset](configuration.md#choose-a-source). A [signed policy](signed-policy.md) cannot contain this setting yet.

## Limit a run

| Limit | Where | What happens |
| --- | --- | --- |
| Time | **Timeout**, 10 minutes by default and up to one day | The agent ends with all programs that it started. |
| Turns | **Max turns**, only Claude Code | The step fails with the code `error_max_turns`. |
| Costs | **Max cost (USD)**, only Claude Code | The step fails with the code `error_max_budget_usd`. Claude Code compares its own estimate, and [a run can cost more](https://code.claude.com/docs/en/cli-reference). |
| Calls, tokens or costs of a job or a process | An [AI budget](ai-usage.md#set-a-budget) of M.Super.Governance.Activities | The next run throws `Super.Extensions.AiBudgetExceededException`. A run that has started goes on. Costs count only for Claude Code. The first run that continues a session from another job [does not count](#follow-each-run). |
| Prompt and schema | 1,000,000 and 20,000 characters | The step fails before the agent starts. |
| Output | 16 MiB for one message and 256 MiB for a run | The agent ends and the step fails. |

Stopping the job ends the agent in the same way. On Windows a [job object](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects) holds the processes. On Linux they share a process group. A program that
moves to a group of its own is found only while the agent still runs.

## Reach the model

The agent contacts its vendor on its own. It does not use the [network settings](outbound-http.md) of Super. Set `HTTPS_PROXY` or the
certificate variables of the agent in **Environment variables**.

The scope passes on only the variables that programs need to start, such as `PATH`, `TEMP` and the home folder, and those that you
add. Names that start with `UIPATH_` are refused. Claude Code also gets `DISABLE_AUTOUPDATER` and
`CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC`, so it does not update itself and sends no usage statistics. Set them yourself to change that.

## Follow each run

With Super Initialize, each run writes one [AI audit record](ai-audit-records.md), also if it failed, was canceled or was stopped by a budget. It has the agent,
the vendor, the model, the session, the tokens, the duration and the outcome. For Claude Code it also has the estimated costs. The prompt and the answer appear only as keyed
hashes, or not at all without a key. The setting **AI text previews** has no effect on these records.

| Number | Meaning |
| --- | --- |
| **Input tokens** | What the agent reports, with tokens from a cache. Claude Code counts only its main conversation here. |
| **Output tokens** | What the agent reports. |
| **Cost (USD)** | An estimate of Claude Code and not your bill. Codex reports none, so the value is 0. |

A continued session of Claude Code reports the costs of the whole conversation in **Cost (USD)**. The audit record has only the new costs, so an
AI budget counts each amount once. For this the process remembers the last total of each kept session. If the session comes from another process,
the total before is unknown and the record of this one run has no costs. Later runs in the same process have them again. Versions of Claude
Code [before 2.1.277](https://code.claude.com/docs/en/agent-sdk/cost-tracking#accumulate-costs-across-multiple-calls) report only the costs of the run itself, so with them the record can be too low.

After a crash Claude Code can report zero costs and tokens. The record leaves such zeros out. If the process then knows no total of the session,
the next run of it has no costs in its record either.

The agent gets the [trace](trace-context.md) of the job in `TRACEPARENT`. Claude Code uses it for
[its own telemetry](https://code.claude.com/docs/en/monitoring-usage) if you turn that on.

Super never captures the arguments of these two activities. The other steps in the body follow the [capture rules](telemetry-capture.md) of the
project, so a later step that gets the answer can be captured. Super masks the API key in such a text only if a step such as **Get Credential**
[read it](secret-masking.md) in the same workflow. Start the display name of the scope with `Private:` to withhold the values and fault messages
of its whole body.

The activities never log the prompt or the answer. The Robot itself logs the properties of activities at the **Verbose** level. Start the display name of a
step with `Private:` to [prevent this](ai-audit-records.md#keep-the-texts-out-of-the-robots-logs).

## Handle errors

All exceptions of this package are in the namespace `Super.CodingAgents.Activities` and derive from `CodingAgentException`.

| Exception | Meaning |
| --- | --- |
| `CodingAgentNotAllowedException` | The project or the operator does not permit this access. Nothing was started. |
| `CodingAgentTimeoutException` | The agent did not finish within **Timeout**. |
| `CodingAgentFailedException` | The agent did not start or ended with an error. **Code** says why. |
| `CodingAgentOutputException` | There is no JSON answer although the step has a schema. |
| `CodingAgentException` | A setting or an input is wrong, the program is missing or there is no scope around the step. |

| Code | Meaning |
| --- | --- |
| `error_max_turns`, `error_max_budget_usd`, `error_max_structured_output_retries`, `error_during_execution` | What Claude Code reports. |
| `api_error` | Claude Code could not use the API, for example because of the key or a rate limit. |
| `turn_failed` | Codex reports a failed turn. |
| `exit_code_1` or another number | The program ended with this exit code and gave no other reason. |
| `no_result`, `output_too_large`, `output_open`, `not_started` | The program ended without a result, wrote too much, left a program with its output behind or did not start. |

**AgentMessage** of `CodingAgentFailedException` has up to 2,000 characters of the agent without the API key and the secret variables. If there was no
result and no message, it is the end of the error output. It is not trusted and can repeat a file or the prompt. The activities therefore never log it and
the message of the exception does not contain it. Read it in a **Catch** and check it before you log it.

The step never repeats a run. **An agent with Edit files can already have changed files before an error.** Work on a copy, and compare it before you use it.

| Problem | Solution |
| --- | --- |
| Cannot find the program | A Robot that runs as a service can have another `PATH` than you. Enter the full path in **Program**. |
| An argument is refused on Windows | npm installs a `.cmd` file. `cmd.exe` could read a part of the JSON Schema as a command, so the step refuses it. Use the native `claude.exe`. Codex takes the schema from a file. For the `codex.cmd` of npm the path of the working folder and the one of the temporary folder cannot contain characters such as `&`, `%` or `!`. |
| The output schema is too long | Windows takes at most 32,767 characters for all arguments of a program. Claude Code gets the schema as an argument, and each quote counts twice. Shorten the schema. |
| Codex cannot start its sandbox | Read about the [Windows sandbox](https://learn.chatgpt.com/docs/windows/windows-sandbox) of Codex. We have not tested it under a robot account. |
| `SUPER_DISABLED` is set | The scope fails, because it cannot read the setting. |
| "There is no valid signed policy" | The operator permits [no run without the policy](signed-policy.md#cache-and-outages). |

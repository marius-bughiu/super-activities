# M.Super.CodingAgents.Activities

Activities that run [Claude Code or the Codex CLI](../coding-agents.md) on the Robot. You install the agent. **It runs with the rights of the Robot
account and follows text that it reads.** Review it like a person who gets this account.

## Destinations

Super itself contacts nobody. It starts a program that contacts its vendor.

| Destination | When | What is sent |
| --- | --- | --- |
| The program `claude` or `codex` on the same computer, or the one that the author names | A step runs the agent | The prompt, the JSON Schema, the API key, and with Super Initialize the trace and span IDs of the job and the [`tracestate`](M.Super.Extensions.md#data) of its caller |
| The services that this program uses, by default those of Anthropic or OpenAI | The agent decides | What the vendor documents. Expect the prompt and the content of files that the agent reads. |

The [network settings](../outbound-http.md) of Super do not apply to the agent. The scope asks Claude Code to send no usage statistics and not to
update itself. It turns off the web search of Codex and the connectors of a ChatGPT account.

## Data

- The agent can read the working folder. Codex can read every file of the Robot account.
- The workflow gets the answer, which is text from outside. Do not let it decide on its own what the job does next.
- With Super Initialize, each run writes one [AI audit record](../ai-audit-records.md) for the sinks in the project. It has the agent, the model, the session, the tokens, the
  costs, the outcome and times. It has hashes of the prompt and the answer only with a redaction key.
- The activities never log the prompt, the answer or the error output of the agent. **AgentMessage** of an exception has up to 2,000 characters
  of what the agent says about an error, without the API key and the secret variables. It can repeat the prompt or a file.

## Local files

- A JSON Schema for Codex is in `schema.json` in a folder `super-coding-agent-*` below the temporary folder during the run. The step deletes it.
- With **Keep sessions** the agent saves conversations in the profile of the user. Super does not delete them. Without it a step cannot continue a conversation. An agent can also write logs of its own there.
- With **Edit files** the agent can change and delete files in the working folder. Codex can also write to temporary folders.

## Secrets

- The API key and the secret variables are `SecureString` inputs. They are only in the environment of the agent, never in its arguments, a log or an error.
- The agent gets a short list of variables from the job, such as `PATH` and `TEMP`, and those that the author adds. It does not get the other
  variables of the Robot. A name that starts with `UIPATH_` is refused.
- Commands that Codex runs do not get the key as a variable. They run under the same account, so this is no strict separation.

## Permissions

The project setting **Most access** (`Super.CodingAgents.MaxAccess`) is the most that a scope can give to an agent. Without it an agent can only read. The operator
can set it for a machine in `SUPER_CODING_AGENTS_MAX_ACCESS`, also to `Off`.

Claude Code has no tool to run commands. Codex runs commands in its own sandbox. **Both rules depend on the agent.** Super does not enforce them. There is no
option to skip them. Use an account with few rights, or a separate machine, for files that you do not trust.

After a run, a timeout or the end of the job, Super ends the agent and what it started, with a job object on Windows and a session of its own on Linux.

## Cryptography

None in this package. The hashes in audit records come from [M.Super.Extensions](M.Super.Extensions.md#cryptography).

## When it fails

It fails closed. A mistake in the setting permits nothing. With `SUPER_DISABLED=true` the scope fails, because it cannot read the setting. An error of the agent, a
missing result and a missing structured answer raise an exception. A run is never repeated, but files that the agent changed before stay changed.

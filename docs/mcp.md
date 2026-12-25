# Use MCP servers in a workflow

**M.Super.Mcp.Activities** calls tools, reads resources and gets prompts of a
[Model Context Protocol](https://modelcontextprotocol.io/specification/2026-07-28) (MCP) server. The
workflow decides which tool runs and with which arguments. No model takes part.

- A local server is a program that the job starts, for example with `npx` or `uvx`.
- A remote server has an HTTPS address and speaks Streamable HTTP.

The robot talks to the server directly. It needs no Integration Service and works with a standalone
Orchestrator or without one. Runs on a licensed Robot and in Studio are
[still open](robot-compatibility.md#check-the-mcp-activities).

## Choose between this package and UiPath

| You want to | Use |
| --- | --- |
| Call a remote tool from Automation Cloud, with a connection that administrators manage | UiPath's [MCP connector](https://docs.uipath.com/integration-service/automation-cloud/latest/user-guide/uipath-uipath-mcp) and its **Run a Tool** activity |
| Give tools to a UiPath agent | An MCP server in Orchestrator, as UiPath [recommends for agents](https://docs.uipath.com/integration-service/automation-cloud/latest/user-guide/uipath-uipath-mcp) |
| Call a tool where [Integration Service is not available](https://docs.uipath.com/overview/other/latest/overview/product-and-feature-availability-across-delivery-options), such as a standalone Orchestrator | This package |
| Use a server on the robot itself, or in a network that only the robot reaches | This package |
| Read resources and prompts, limit a project to named tools, or keep an audit record of each call | This package |
| Let a model choose the tools | An agent. This package has no model. |

## Call a tool

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) and install the package.
2. Place **Super Initialize** first. The activities also work without it, but then calls leave no audit record.
3. Add the server and its tools to [the allow-list](#allow-servers-and-tools).
4. Add **MCP Client Scope** and describe the server.
5. Put **Call MCP Tool** into its body. Set **Tool** and either **Arguments (JSON)** or **Arguments**.
6. Check **Is error**. A tool that reports a failure of its own does not end the workflow.

The [sample](../samples/mcp-client/README.md) shows these steps with a public test server.

| Activity | Result |
| --- | --- |
| **List MCP Tools** | Name, description, input and output schema of each tool, and whether the project allows it |
| **Call MCP Tool** | **Text**, **Structured content** and **Content** as JSON, and **Is error** |
| **List MCP Resources** | Address, name, type and size of each resource |
| **Read MCP Resource** | **Text**, and **Contents** with the parts as text or bytes |
| **Get MCP Prompt** | **Text**, and **Messages** with their roles |

One scope holds one connection. Activities in a **Parallel** inside it can use it at the same time. The job cannot be
suspended inside the scope, because a program cannot move to another executor.

## Allow servers and tools

Set **Project Settings → MCP → Allowed servers and tools** to a JSON object, or to a reference such as
`asset:McpServers`:

```json
{"servers":[
  {"command":"npx","arguments":["-y","@modelcontextprotocol/server-everything@2.5.0","stdio"],"tools":["echo","get-*"]},
  {"command":"dotnet","arguments":["C:\\Tools\\OrderServer.dll","*"],"variables":["ORDER_API_KEY"],"tools":["find_order"]},
  {"url":"https://mcp.example.com/mcp","tools":["search_orders"]}
]}
```

**A blank list allows nothing.** A tool can do whatever its server can do, so a forgotten setting must not pass for a
decision. The first run then fails with a message that names the setting. Nothing has started or left the robot by
that time.

- **url** must match the whole address, including the path and the query.
- **command** and **arguments** must match what the scope uses. A last argument `*` allows any further arguments.
- **variables** lists the names of the environment variables that the scope may set. It must name every one, because
  a variable such as `PATH` or `NODE_OPTIONS` can make an allowed program run something else. The values are not checked.
- **tools** lists names. A name that ends in `*` allows every tool that starts with it. Without **tools** no tool can
  run, but the workflow can list tools and use resources and prompts.

The scope checks the server before it starts a program or sends a request. **Call MCP Tool** checks the tool before
each call. Both throw `McpNotAllowedException`. A mistake in the JSON stops the scope too.

The list prevents mistakes and limits what a model can choose. It does not confine the author of a workflow, who can start
programs with other activities. The scope also does not check the **Working folder**. A configuration file in it, such
as `.npmrc`, can change what `npx` downloads.

The setting follows the usual [order of sources](configuration.md). The environment variable
`SUPER_MCP_ALLOWED_SERVERS` or the machine file therefore replaces the value of a project. A project could also be
published with another list, so review the setting like code. The operator's
[signed policy](signed-policy.md#settings-with-their-own-rule) can narrow the list of every project. It cannot add to it.
It also stands above the variable and the machine file.

## Start a local server

| Property | Meaning |
| --- | --- |
| Command | A name in the `PATH` of the job or a full path. The scope never looks in the project folder or the current directory. A `PATH` that you set for the server does not change which program starts. |
| Arguments | One text for each argument, without quotes |
| Environment variables, Secret environment variables | What the server needs, such as an API key from a Credential asset. The [allow-list](#allow-servers-and-tools) must contain the names. |
| Working folder | A full path. Blank uses the current directory of the job. |
| Allow unpinned package | Off. See below. |

The server does not inherit the variables of the job, because these can hold credentials. It gets the ones that you
name, a `PATH` without relative folders and [a few that programs need to start](../src/Shared/Processes/ChildEnvironment.cs),
such as `TEMP`, `HOME` and `SystemRoot`. A server that needs a proxy or a certificate file needs those variables too.

### Pin the version

`npx example-server` runs the newest release of its author on every robot, without a review. The scope refuses this for
`npx`, `npm exec`, `pnpm dlx`, `yarn dlx`, `bunx`, `uvx`, `uv tool run`, `pipx run`, `dnx`, `dotnet tool exec`,
`docker run` and `podman run`, also when `cmd /c` starts them. It checks the packages that `--with` adds for `uvx`, `uv tool run`,
`uv run` and `pipx run` too. Write the exact version:

| Launcher | Argument |
| --- | --- |
| npx | `@scope/server@1.2.3` |
| uvx, pipx | `server==1.2.3` |
| dnx | `Server@1.2.3` |
| docker, podman | `image@sha256:…` |

A pin fixes the package but not always its dependencies. npm resolves these at each installation. For a
production robot, install the server once from a lock file and start it with its full path.
**Allow unpinned package** turns the check off for one scope. The scope cannot see what a script, a shell or a
requirements file starts.

The version must belong to the package or image that runs. One in the value of an option or behind the image does not
count. The scope knows the common options of each launcher. After another one in front of the package, the next word could
be its value or the package, so the scope refuses the command. Write such an option and its value as one argument,
for example `--option=value`. For `docker` and `podman`, an option without a value works as `--option=true`.

### Know when the server ends

The scope closes the input of the server when the body ends, fails or is canceled. It gives the server two seconds and
then ends it, together with every process that it started. On Windows a
[job object](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects) holds these processes, and on Linux a
[session of their own](https://man7.org/linux/man-pages/man1/setsid.1.html).

- **Stop** in Orchestrator only asks a job to end. The scope continues until the body returns, as described for
  [locks](coordination.md#stop-does-not-interrupt-a-scope).
- **Kill** can end the executor before the scope runs its last step. Windows then ends the server together with the
  executor. On Linux the server sees that its input is closed and has to end on its own.
- A process on Linux that starts a session of its own leaves the group. The scope then finds it only while its parent
  runs.
- A container is no process of the scope. The container service runs it, and `docker run` only passes the messages on. The
  container ends when its server ends after its input is closed, which most servers do. If the scope has to end
  `docker run` instead, the container can stay. Set `--rm` and leave out `--detach` and `--restart`.

### Read the errors of a server

Only messages of the protocol belong on the standard output of a server. Lines of other text are ignored. The scope
keeps the last 8 KiB of its error output, from the start of a line. If the server does not get ready, the log shows this
text under [`SUPER-D027`](diagnostics.md#stable-diagnostic-codes), without the values of your variables and after
[redaction](redaction-policy.md). Values of up to three characters stay in it. Once a call was made,
the text could repeat its arguments and stays out of the log.

## Connect to a remote server

Set **Transport** to **Streamable HTTP** and **URL** to an `https` address. Plain `http` works only for this machine.
The requests use the [outbound HTTP settings](outbound-http.md) of the project for proxy, certificates and
TLS version. The scope does not follow redirects.

Only sign-in without a user is possible. Choose one:

| Server expects | Set |
| --- | --- |
| A fixed token | **Bearer token** |
| An API key in a header | **Secret headers** |
| OAuth 2.0 client credentials | **Token endpoint**, **Client ID**, **Client secret** and **OAuth scopes** |
| Any other OAuth client authentication, or Microsoft Entra ID | **Bearer token** from [Get OAuth Token](oauth.md) |

Read secrets from a [Credential asset](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential).
With client credentials the scope follows the [MCP extension for this grant](https://modelcontextprotocol.io/extensions/auth/oauth-client-credentials).
It asks for a token for the URL of the server, keeps it in memory and gets another one when it expires or the server
refuses it. It sends the client ID and secret with HTTP Basic. Microsoft Entra ID
[rejects the `resource` parameter](https://learn.microsoft.com/en-us/entra/identity-platform/reference-error-codes) of
that extension, so use **Get OAuth Token** there.

The scope does not search for the token endpoint on its own. A server would otherwise decide where your
secret goes.

## Do not trust the server

Names, descriptions, results and error messages come from somebody else. A result can contain instructions for a
model or a link that sends data away.

- Pass a result to a model only after a [guardrail](guardrails.md) has checked it.
- Do not decide by the annotations of a tool, such as `readOnlyHint`. The specification calls them hints. **List MCP
  Tools** leaves them out.
- The text of an error is in the property `ServerMessage` of `McpRequestException`. The message of the exception and
  the log contain only the code.
- The activities never log arguments or results. The Robot itself logs the properties of activities at the
  **Verbose** level. Start the display name of a step with `Private:` to [prevent this](ai-audit-records.md#keep-the-texts-out-of-the-robots-logs).

| Limit | Value |
| --- | --- |
| Size of one message | 16 MiB |
| Nesting of a message | 64 levels |
| Nesting of the arguments | 32 levels |
| Entries and pages of one list | 5,000 and 100 |
| Size of all pages of one list | 16 MiB |

## Follow each call

With Super Initialize, every activity in the scope writes one [AI audit record](ai-audit-records.md), also for a call that was
blocked, failed or canceled. It names the server, the method and the tool, how long the call took and how it ended. The
arguments and the result appear only as [keyed hashes](#check-a-hash), or not at all without a key. The setting **AI text
previews** has no effect on these records. Set **Server name** to a
name that your auditors know. Otherwise the record has the host or the program.

| Outcome | Meaning |
| --- | --- |
| `completed` | The server answered. |
| `failed` | An error of the server, the protocol or the network. A tool that reported an error has the error type `tool_error`. |
| `canceled` | The job was canceled or the time ran out. The tool may still have done its work. |
| `blocked` | The allow-list does not contain the tool, or an [AI budget](#stay-within-an-ai-budget) is used up. The error type names the exception for a budget. Nothing was sent. |

### Check a hash

A record has an HMAC-SHA-256 of these texts. **Hash for Join** in [M.Super.DataProtection.Activities](data-protection.md#create-a-join-key)
gives the same value for the same text and key.

| Activity | Input hash | Output hash |
| --- | --- | --- |
| **Call MCP Tool** | **Arguments (JSON)** exactly as you set it. For **Arguments**, compact JSON in the order of the dictionary. `{}` without arguments. | **Content**. If the tool returns **Structured content**, a line feed and this text follow. |
| **Read MCP Resource** | **URI** | **Text**. A part with bytes counts as its Base64 text. |
| **Get MCP Prompt** | `{"name":"…","arguments":{…}}` as compact JSON | **Text**. A message without a text counts with its **Content**. |
| **List MCP Tools**, **List MCP Resources** | None | None |

In compact JSON there are no spaces between the elements. Letters such as `ü` stay as they are. An emoji becomes a `\u` sequence. To
compare hashes without this detail, use **Arguments (JSON)** and keep its text.

### Know what telemetry sees

Super does not capture the inputs of the scope and of the activities in this package. All other steps in the body follow the
[capture rules](telemetry-capture.md) of the project. If one of them fails, its own fault event can have the message. The scope
passes the exception on without a message, so [Record Exception](custom-spans.md) after the scope adds only its type.
Start the display name of the scope with `Private:` to hide the values and messages of its whole body.

### Stay within an AI budget

With **Super Initialize** and [M.Super.Governance.Activities](ai-usage.md) in the project, each activity in the scope counts as
one AI call. It checks the [budgets](ai-usage.md#set-a-budget) first. If one is used up, it throws
`Super.Extensions.AiBudgetExceededException` and sends nothing. The scope itself has no such check, so the server can still start.
Catch the exception around the scope or inside it to go on without the tool.

### Continue the trace

Each request carries the [trace context](trace-context.md) of the job in its `_meta` field. A server with
OpenTelemetry can continue the trace. If the caller of the job sent a `tracestate`, the server gets this text as it is.

## Handle errors

All exceptions of this package are in the namespace `Super.Mcp.Activities` and derive from `McpException`. An exception
of another step in the body leaves the scope unchanged.

| Exception | Meaning |
| --- | --- |
| `McpNotAllowedException` | The project does not allow the server, the tool or an environment variable. |
| `McpConnectionException` | The server did not start, ended, refused the credentials or broke the protocol. |
| `McpTimeoutException` | No answer within **Connect timeout** or **Request timeout**. Both are one minute by default. |
| `McpRequestException` | The server refused the request. **Code** says why, for example -32602 for wrong arguments or an unknown tool. |
| `McpException` | A setting or an input is wrong, such as invalid JSON in **Arguments (JSON)**, or there is no scope around the activity. |

An [AI budget](#stay-within-an-ai-budget) adds `Super.Extensions.AiBudgetExceededException`, which does not derive from `McpException`.

The activities never repeat a call that a server may have run. Put **Call MCP Tool** into
[Retry With Backoff](../src/Super.Activities/Documentation/activities/RetryWithBackoff.md) only if the tool can
run twice without harm.

| Problem | Solution |
| --- | --- |
| Cannot find the program | A Robot that runs as a service can have another `PATH` than you. Use the full path. |
| The first start times out, or a slow start uses an [older revision](mcp-client.md#protocol-revisions) | `npx` and `uvx` download the package. Raise **Connect timeout** or install the server beforehand. |
| `SUPER_DISABLED` is set | The scope fails, because it cannot read the allow-list. Turn off single extensions [instead](configuration.md#start-with-the-two-operations-switches). |
| A server or tool is refused although the project lists it | The [signed policy](signed-policy.md#settings-with-their-own-rule) of the operator does not. The message and `SUPER-D038` in the log say so. |
| "There is no valid signed policy" | The operator permits [no run without the policy](signed-policy.md#cache-and-outages). |
| The server supports none of the revisions | See [which ones work](mcp-client.md#protocol-revisions). |
| An argument is refused on Windows | `npx` is a `.cmd` file there. `cmd.exe` could read characters such as `&` or `%` as a command, so the scope refuses them. The path of a `.cmd` or `.bat` file must not contain `%` or `!`. Start `node.exe` with the script of the server instead. |
| The server describes a tool with invalid rules for HTTP headers | [**List MCP Tools**](../src/Super.Mcp.Activities/Documentation/activities/ListMcpTools.md) leaves out such a tool, and **Call MCP Tool** does not run it. Ask the operator of the server to correct it. |

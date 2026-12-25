Use these activities to call tools, read resources and get prompts of Model Context Protocol servers. A server is a
program that the job starts, or it has an HTTPS address. The package works in Windows and cross-platform projects and
needs no Integration Service. Verification on a live Robot and in Studio is pending.

## Choose an activity

- [MCP Client Scope](activities/McpClientScope.md) connects to one server. All other activities work inside it.
- [List MCP Tools](activities/ListMcpTools.md) returns the tools and their schemas.
- [Call MCP Tool](activities/CallMcpTool.md) runs one tool.
- [List MCP Resources](activities/ListMcpResources.md) and [Read MCP Resource](activities/ReadMcpResource.md) get data.
- [Get MCP Prompt](activities/GetMcpPrompt.md) fills a prompt template of the server.

## Allow a server first

Set **Allowed servers and tools** in Project Settings. A blank list allows nothing. The [settings page](settings.md)
has the key and an example. The **url** must match as a whole. **command** and **arguments** must match what the
scope uses. A last argument `*` allows any further arguments. **variables** must name each environment variable that the
scope sets. **tools** lists names, and a name that ends in `*` stands
for all that start with it.

## Handle errors

| Exception in `Super.Mcp.Activities` | Meaning |
| --- | --- |
| `McpNotAllowedException` | The project does not allow the server, the tool or an environment variable. Nothing was sent. |
| `McpConnectionException` | The server did not start, ended, refused the credentials or broke the protocol. |
| `McpTimeoutException` | No answer in time. The tool may still have done its work. |
| `McpRequestException` | The server refused the request. **Code** has the reason. **ServerMessage** has text of the server. |
| `McpException` | A setting or an input is wrong, or there is no scope around the activity. All others derive from it. |

A tool that fails on its own terms throws nothing. Check **Is error**.

With M.Super.Governance.Activities in the project each activity in the scope counts as an AI call. If the
[AI budget](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) of the job or the process is used up, it throws
`Super.Extensions.AiBudgetExceededException` and sends nothing.

Texts of a server are not trusted. The activities never log arguments or results. The
[online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/mcp.md) explains sign-in, limits and audit records.

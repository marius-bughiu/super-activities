# M.Super.Mcp.Activities

Activities that let a workflow use tools, resources and prompts of a [Model Context Protocol server](../mcp.md). **A tool can do
whatever its server can do.** Review each server like a package.

## Destinations

The project setting **Allowed servers and tools** (`Super.Mcp.AllowedServers`) lists what a workflow may use. An empty list
allows nothing. The operator can set the list for a machine in `SUPER_MCP_ALLOWED_SERVERS`, and a
[signed policy](../signed-policy.md) can narrow it.

| Destination | When | What is sent |
| --- | --- | --- |
| The HTTPS address of a listed server, or `http://` on the same computer | A step in **MCP Client Scope** uses it | Requests of the protocol, tool arguments, the headers that the author adds, and with Super Initialize the trace and span IDs of the job and the [`tracestate`](M.Super.Extensions.md#data) of its caller |
| The HTTPS token address that the author names | The scope signs in with a client ID and secret | Client ID, client secret, scope |
| A program on the same computer | The list has a command | The same requests through standard input. The program decides what it contacts. Launchers such as `npx` download packages. |

Requests use the [network settings](../outbound-http.md), and redirects are refused. The scope rejects a launcher
command without an exact package version.

## Data

- The server gets the arguments of a call. The workflow gets the answer, which is text from outside. Do not let it decide on
  its own what the job does next.
- With Super Initialize, each activity in the scope writes one [AI audit record](../ai-audit-records.md) for the sinks in the project, also
  for a call that was blocked. It has the server label, the tool, the outcome and times. It has hashes of the arguments and the result only with a redaction key.
- The activities never log arguments or results. If a program ends before it is ready, the warning `SUPER-D027` has up to the
  last 8 KiB of its error output, filtered by the [redaction rules](../telemetry-capture.md).

## Local files

None. A started program can write what its account can write. `mcp.example.com` in the code is only an example in Studio.

## Secrets

- The bearer token, secret headers and client secret are `SecureString` inputs. They go only to the address in the scope.
- A program gets a short list of variables from the job, such as `PATH` and `TEMP`, and those that the author adds. It does
  not get the other variables of the Robot, which can contain credentials.
- The proxy password comes from the [network settings](../outbound-http.md#route-through-a-proxy).

## Permissions

A started program has all rights of the account that runs the job. When the scope ends, Super also ends the program and what
it started, with a job object on Windows and a session of its own on Linux.

## Cryptography

TLS for requests to a server, from [M.Super.Extensions.Core](M.Super.Extensions.Core.md#cryptography). The hashes in audit
records come from [M.Super.Extensions](M.Super.Extensions.md#cryptography).

## When it fails

It fails closed. A server or tool that is not on the list raises `McpNotAllowedException` before anything is sent or
started. A mistake in the list allows nothing. With `SUPER_DISABLED=true` the scope fails, because it cannot read the list. A call
that a server may have run is never repeated.

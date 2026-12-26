# How the MCP client works

This page is for maintainers of [M.Super.Mcp.Activities](mcp.md).

## Why there is no SDK

The package has [its own small client](../src/Super.Mcp.Activities/Protocol) instead of the official
[C# SDK](https://github.com/modelcontextprotocol/csharp-sdk). We compared it with
[ModelContextProtocol.Core 2.5.0](https://www.nuget.org/packages/ModelContextProtocol.Core/2.5.0) in December 2026.

| Question | Finding |
| --- | --- |
| Does it load in an activity? | No. The [binding comparison](../tools/robot-checks/binding/README.md) loads a workflow host that already uses its own `System.Diagnostics.DiagnosticSource`. On .NET 6, 8 and 10 the SDK then fails with a `FileLoadException`, because it needs version 11. |
| What would it bring? | A .NET 6 or .NET 8 project gets the `netstandard2.0` build with ten more packages, among them `System.Text.Json` 11.0.1 and `Microsoft.Extensions.AI.Abstractions`. A project that pins `System.Text.Json` 10 no longer restores. |
| Would an older version help? | 1.4.2 needs `DiagnosticSource` 10, which [fails in the same way](app-insights-exporter.md) on .NET 6 and 8. It does not know the revision 2026-07-28. |
| Is the license a problem? | No. Apache-2.0 is on the [list](../.github/workflows/dependencies.yml). |

The client needs only requests, so it is small. The SDK also has servers, sampling, tasks and sign-in
with a browser. The comparison shows what happens in a plain .NET host. It was not repeated on a Robot.

Reconsider this when the oldest supported executor runs on a .NET version with the `DiagnosticSource` that the SDK needs.

The [test server](../tests/Super.Mcp.TestServer) uses the SDK. It runs as a process of its own on .NET 10, so
its libraries never reach the test process or a package.
[`super mcp`](trace-command.md#why-these-libraries) in the CLI uses the SDK too. It is a .NET 10 program of its own and never loads in an activity.

## Protocol revisions

| Revision | Support | Tested with |
| --- | --- | --- |
| [2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28/changelog) | Yes, preferred | SDK server that speaks only this one, and one that speaks all |
| [2025-11-25](https://modelcontextprotocol.io/specification/2025-11-25/changelog) | Yes | SDK server that speaks only this one, and one that speaks all |
| [2025-06-18](https://modelcontextprotocol.io/specification/2025-06-18/changelog) | If the server chooses it | SDK server that speaks only this one |
| 2025-03-26 and 2024-11-05 | No, also not HTTP with a separate SSE endpoint | |

**Automatic** follows the [rules for clients of both eras](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning).
It sends `server/discover` first. A server that answers with its revisions gets requests of 2026-07-28, each of which
stands alone. An older server refuses the question and then gets the `initialize` handshake of 2025-11-25.

A server that says nothing can be an old one that ignores the question, or a new one that is still starting, for example
while `npx` downloads it. The question stays open meanwhile:

1. After half of **Connect timeout** the client sends a `ping`. Any answer shows that the server is awake.
2. If an awake server still leaves the question without an answer, it gets the handshake.
3. After three quarters of the time, a server that has said nothing at all gets the handshake too.

The client does not send the handshake earlier, because it ties a server with both protocols to the old one. The SDK
server then refuses `server/discover`. A server that needs more than three quarters of the time to start can
therefore end up with 2025-11-25. Raise **Connect timeout** or select the revision to prevent that.

**2026-07-28** and **2025-11-25** in **Protocol version** never use another revision, and the server has the whole
time for its first answer. Pin 2025-11-25 for a server that hangs on the first question.

## What it does not do

| Feature | Behavior |
| --- | --- |
| Sampling, elicitation, roots | Not declared. A server that asks for input anyway gets an error, and the call fails. |
| Sign-in with a browser | Not possible without a user. |
| Notifications, subscriptions, the GET stream | Ignored or not opened. A list is read again each time. |
| Resuming a broken stream | The call fails, because it is not known whether the tool ran. |
| Resource templates, lists of prompts, completion | No activity |
| Validation against the schemas of a tool | None. Use [Validate JSON Schema](json-activities.md) on the texts. |

## Rules of the code

- [McpPolicy.Demand](../src/Super.Mcp.Activities/McpPolicy.cs) is the only decision about a server or a tool.
  [McpServerList](../src/Shared/Policy/McpServerList.cs) reads the list, and the [signed policy](signed-policy.md) narrows it with the same code.
- [McpActivity](../src/Super.Mcp.Activities/McpActivity.cs) owns the record of a call. Its last step
  reports in a `finally` block, and an abort reports what is still open.
- Requests use the profile of [OutboundHttp](outbound-http.md). The time limit of the scope replaces the one of the
  client, because a tool may take longer than a telemetry event.
- A wrong input or setting throws `McpException` and no exception of .NET, because workflows catch it by type.
- The hash of a record covers a text that the workflow [has too](mcp.md#check-a-hash). Changing its form breaks the
  comparison with stored records.
- An exception never contains text of the server, a URL or an argument.
- Each request keeps the revision and the session that it was sent with, in [McpLink](../src/Super.Mcp.Activities/Protocol/McpTransport.cs).
  Branches of a workflow can therefore lose a session together, and only the first one starts it again.
- A lost session of 2025-11-25 starts again once. The server answers 404 before it runs anything, so the request can
  go out again. The same holds for a 401 with an OAuth token and for a
  [header that the server misses](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http).
- A tool with invalid header rules is never called after a list has shown them, also not in that second attempt.
- [PackageLauncher](../src/Shared/Processes/PackageLauncher.cs) lists the options of each launcher with and without a value.
  Add an option only if you know which kind it is. A wrong kind hides the package that runs.

[Shared source](../src/Shared) keeps the parts that other packages use too:

| Folder | Contents | Also in |
| --- | --- | --- |
| [OAuth](../src/Shared/OAuth) | Token request and response | HTTP, Audit, SIEM |
| [Scopes](../src/Shared/Scopes) | Work outside the workflow thread, and the check against suspension | Coordination, Messaging, CodingAgents |
| [Processes](../src/Shared/Processes) | Child processes, their environment and their end | CodingAgents. Governance takes only `PackageLauncher.cs`. |

### Child processes

[ChildProcess](../src/Shared/Processes/ChildProcess.cs) starts a program by its full path, which
[ProgramPath](../src/Shared/Processes/ProgramPath.cs) finds. Search the `PATH` of the executor, not one from the inputs of
an activity. `Errors` returns the end of the error output. Pass every secret of the child to its method `Without`, which
also removes the rest of one that the size limit cut.

- **Windows.** The program goes into a job object right after it starts. The job ends all its processes when its handle
  closes, also when the executor is killed. .NET 6 cannot start a process inside a job. A child that starts in the first
  moment is outside it, and only `Process.Kill` for the whole tree finds it.
- **Linux.** `setsid` from util-linux starts the program in a new process group. The end signal goes to the
  whole group. The program is `/usr/bin/setsid` or `/bin/setsid`. Without it only the kill by parent works.
- **macOS.** There is no `setsid` program. The kill by parent misses a process whose parent ended before. This matters
  only for development. The package was not tested for robots on macOS.

**Batch files.** Windows starts a `.cmd` or `.bat` file such as `npx.cmd` with the `cmd.exe` of the system on its own, so
`ChildProcess` does not name `cmd.exe`. The quotes that .NET puts around arguments are not made for `cmd.exe`. `CheckBatch`
therefore refuses each character that `cmd.exe` could run or replace. A test starts a real batch file with redirected streams.

The tests end servers with a program that a server started and forgot. They run on Windows and Linux in
[CI](../.github/workflows/ci.yml).

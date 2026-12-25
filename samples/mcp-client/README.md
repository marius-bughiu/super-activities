# Call a tool of a local MCP server

[Main.xaml](Main.xaml) is a Visual Basic workflow with the [MCP activities](../../docs/mcp.md). It starts
the public test server [`@modelcontextprotocol/server-everything`](https://github.com/modelcontextprotocol/servers/tree/main/src/everything)
with `npx`, writes the names of the allowed tools and calls **echo**. It needs no account and no Integration Service.

| Argument | Meaning |
| --- | --- |
| `in_Message` | Text for the tool |
| `out_Answer` | `Echo: ` and the text |

## Run it

1. Install [Node.js](https://nodejs.org) 24 or later, which version 2.5.0 of the server requires. Check that the robot's
   account finds `npx`.
2. Create a Visual Basic project for Windows or cross-platform. Install `M.Super.Mcp.Activities` and
   `UiPath.System.Activities`, and copy the file into it.
3. Paste this line into **Project Settings → MCP → Allowed servers and tools**:

   ```json
   {"servers":[{"command":"npx","arguments":["-y","@modelcontextprotocol/server-everything@2.5.0","stdio"],"tools":["echo"]}]}
   ```

4. Run the file with a value for `in_Message`. The first run downloads the server. If it takes longer than a minute,
   raise **Connect timeout**.

## Try the limits

- Remove `echo` from the list. **Call MCP Tool** throws `McpNotAllowedException` and nothing is sent.
- Remove `@2.5.0` from **Arguments** and from the list. The scope asks for an exact version.
- Watch the process list. The server ends with the scope.

The names of the two steps with your text start with `Private:`, so the Robot's Verbose log leaves it out.

The [test](../../tests/Super.Mcp.Activities.Tests/SampleTests.cs) runs this file with the server of this repository, which
has the same echo tool. It does not download the npm package, so the combination with `server-everything` is not
verified.

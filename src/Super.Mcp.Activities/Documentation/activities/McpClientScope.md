## Placement

Put the activities that use the server into **Body**. The scope opens one connection for them and closes it at the end.
Place **Super Initialize** first in each entry point for **SUPER-001**. Without it the calls work but leave no audit record.
The scope checks the project setting **Allowed
servers and tools** before it starts a program or sends a request.

The job cannot be suspended in the body. An activity that waits for a form or another job there is a validation error.

## Local server

Select **Stdio** and set **Command** to a name in the `PATH` of the job or a full path. The scope never looks in the project folder.
`npx`, `uvx`, `docker` and similar programs need an exact version, such as `@scope/server@1.2.3`, unless you select **Allow unpinned
package**. Write an uncommon option in front of the package as `--option=value`. Otherwise the scope cannot tell its value from the package
and refuses the command.

The server gets only the variables that you name and those that programs need to start. **Allowed servers and tools**
must contain each name that you set in **Environment variables** and **Secret environment variables**. It ends with the scope, together
with the processes that it started. A container ends only if its server ends after its input is closed. Use `--rm` for it, and
not `--detach` or `--restart`.

## Remote server

Select **Streamable HTTP** and set **URL** to an `https` address. Bind **Bearer token**, **Secret headers** or the
**Client secret** to the password of **Get Credential**. **Token endpoint**, **Client ID** and **Client secret** make the
scope get its own access token. The outbound HTTP settings of Super Extensions apply.

## Telemetry

Super does not capture the inputs of the scope. The steps in the body follow the capture rules of the project. Start the
display name of the scope with `Private:` to hide their values too.

## Protocol version

**Automatic** uses 2026-07-28 if the server supports it, then 2025-11-25, and accepts 2025-06-18 if the server chooses it.
The other values accept only their own revision.

## Minimal XAML

```xml
<super:McpClientScope Command="npx"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:s="clr-namespace:System;assembly=System.Private.CoreLib"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Mcp.Activities;assembly=Super.Mcp.Activities">
  <super:McpClientScope.Arguments>
    <InArgument x:TypeArguments="s:String[]">[{"-y", "@modelcontextprotocol/server-everything@2.5.0", "stdio"}]</InArgument>
  </super:McpClientScope.Arguments>
  <super:McpClientScope.Body>
    <ActivityAction>
      <Sequence DisplayName="Use the server" />
    </ActivityAction>
  </super:McpClientScope.Body>
</super:McpClientScope>
```

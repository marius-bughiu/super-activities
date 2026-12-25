## Placement

Place it in an [MCP Client Scope](McpClientScope.md). It reads all pages of the list.

**Tools** contains `McpTool` objects with **Name**, **Title**, **Description**, **InputSchema** and **OutputSchema** as JSON
texts. **IsAllowed** says whether the project allows the tool. The list also has tools that it does not allow, so that
you can choose. Names and descriptions come from the server. Do not trust them.

A server can ask a client to repeat arguments in HTTP headers. Tools that ask for this in an invalid way are left out, and
the log has the warning `SUPER-D028`. **Call MCP Tool** does not run them either.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Mcp.Activities;assembly=Super.Mcp.Activities">
  <super:ListMcpTools />
</Sequence>
```

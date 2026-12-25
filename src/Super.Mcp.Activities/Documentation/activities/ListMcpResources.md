## Placement

Place it in an [MCP Client Scope](McpClientScope.md). It reads all pages of the list.

**Resources** contains `McpResource` objects with **Uri**, **Name**, **Title**, **Description**, **MimeType** and **Size**.
Use **Uri** for [Read MCP Resource](ReadMcpResource.md). Templates for further addresses are not in the list. The texts come from the server.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Mcp.Activities;assembly=Super.Mcp.Activities">
  <super:ListMcpResources />
</Sequence>
```

## Placement

Place it in an [MCP Client Scope](McpClientScope.md). **URI** is the address of a resource, from
[List MCP Resources](ListMcpResources.md) or the documentation of the server. The server resolves it. The activity
opens no file and no other address.

**Text** joins the text parts. **Contents** has every part with its **MimeType** and either **Text** or **Data** as bytes.
Check the data before you save or open it.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Mcp.Activities;assembly=Super.Mcp.Activities">
  <super:ReadMcpResource Uri="orders://4711" />
</Sequence>
```

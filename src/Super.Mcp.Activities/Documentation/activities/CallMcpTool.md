## Placement

Place it in an [MCP Client Scope](McpClientScope.md). The project setting **Allowed servers and tools** must
name the tool. Otherwise the activity throws `McpNotAllowedException` and sends nothing.

Set the arguments once. **Arguments (JSON)** takes one JSON object. **Arguments** takes a dictionary with texts, numbers,
Booleans, dates, lists and further dictionaries.

**Text** joins the text blocks of the result. **Structured content** has the JSON of tools with an output schema, and
**Content** has all blocks with images and links. All of it comes from the server. Do not trust it.

Check **Is error**. It is true when the tool reports a failure of its own, and **Text** then says why. The
activity throws an exception if there is no result, for example `McpRequestException` for wrong arguments. Invalid JSON and
other wrong inputs throw `McpException` before anything is sent. A tool that **List MCP Tools** left out because of its invalid
header rules throws `McpConnectionException`. The activity never repeats
a call that the server may have run.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Mcp.Activities;assembly=Super.Mcp.Activities">
  <super:CallMcpTool Tool="search_orders" ArgumentsJson="{}{&quot;customer&quot;:4711}" />
</Sequence>
```

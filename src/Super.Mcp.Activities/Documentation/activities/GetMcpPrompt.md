## Placement

Place it in an [MCP Client Scope](McpClientScope.md). **Prompt** is the name of a template on the server.
**Arguments** fills its placeholders with texts.

**Messages** has the messages with their **Role**, **Text** and **Content** as JSON. **Text** joins their texts. The activity
does not call a model. A prompt from a server is untrusted text, so check it before you pass it to one.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Mcp.Activities;assembly=Super.Mcp.Activities">
  <super:GetMcpPrompt Prompt="review" />
</Sequence>
```

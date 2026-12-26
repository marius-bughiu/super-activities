## Placement

Place it in a [Coding Agent Scope](CodingAgentScope.md). Each step starts the agent, sends **Prompt** and waits for the end. Text
that you add to the prompt can contain instructions, and the agent can follow them.

**Text** has the last message. With **Output schema (JSON)** the agent answers with JSON in **Structured output (JSON)**. The activity
throws `CodingAgentOutputException` if there is none. It checks that Codex returned JSON, but not that it follows the schema. Use Validate
JSON Schema of M.Super.Json.Activities if the next step depends on it.

For Codex each object in the schema needs `"additionalProperties": false` and all its properties in `required`.

To continue a conversation, select **Keep sessions** in the scopes of both runs and pass **Session ID** of the first run to **Continue session**.

**Cost (USD)** is an estimate of Claude Code. Codex reports no costs, so the value is 0. **Denied tools** has the names of the tools that
the agent wanted to use and could not. An empty list does not prove that the agent did what you asked.

The activity never repeats a run. An agent with **Edit files** can already have changed files before an error.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.CodingAgents.Activities;assembly=Super.CodingAgents.Activities">
  <super:RunCodingAgent Prompt="Which of these files have no order number?" />
</Sequence>
```

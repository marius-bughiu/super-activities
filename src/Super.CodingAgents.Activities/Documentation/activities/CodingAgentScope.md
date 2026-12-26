## Placement

Place it around the [Run Coding Agent](RunCodingAgent.md) steps that share an agent and a folder. The scope itself starts no
program. The body cannot suspend the job.

Set **Working folder** to a folder with only the files that the agent needs. A whole drive, the home folder of the user and
each folder above it are refused, also behind a link or junction.
**API key** can stay blank if the agent gets its credentials in another way, for example through **Secret environment variables** or
a saved login of Codex.

**Access** is Read only by default. **Edit files** needs the project setting **Most access** with the value `EditFiles`. Otherwise the scope throws
`CodingAgentNotAllowedException`.

**Timeout** applies to each run. **Max turns** and **Max cost (USD)** work only with Claude Code, which compares its own
estimate with the amount. A run can cost more.

The agent gets no variables of the job, apart from those that programs need to start. Add others, such as `HTTPS_PROXY`,
to **Environment variables**. Names that start with `UIPATH_` are refused.

## Minimal XAML

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.CodingAgents.Activities;assembly=Super.CodingAgents.Activities">
  <super:CodingAgentScope Agent="ClaudeCode" WorkingFolder="C:\Data\Orders">
    <super:CodingAgentScope.Body>
      <ActivityAction>
        <super:RunCodingAgent Prompt="Which of these files have no order number?" />
      </ActivityAction>
    </super:CodingAgentScope.Body>
  </super:CodingAgentScope>
</Sequence>
```

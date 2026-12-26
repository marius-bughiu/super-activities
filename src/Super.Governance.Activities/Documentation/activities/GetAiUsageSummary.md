## Placement

Start the workflow with **Super Initialize**. Counting is on by default and needs no switch. Place **Get AI Usage
Summary** wherever you want to read the counts so far, for example at the end of the process.

To protect an AI step of UiPath, place the activity right before the step and select **Fail if a budget is
used up**. Super cannot stop such a step itself. Do this before each AI step. The activities
of M.Super.Mcp.Activities and **Run Coding Agent** check the budget on their own.

## Read the result

**The numbers are estimates by Super and not billing data.** UiPath's own report decides what you pay.

**JSON** holds the calls, their duration, tokens, estimated units, reported cost, groups and budgets as one document.
**Table** has the same data in rows with the columns `Section`, `Name`, `Value` and `Detail`. Its first row repeats
the note about billing. **Calls** is the number of AI calls. The counts belong to this workflow. Only the budgets have
the total of the job or the process.

**Budget used up** is true if a budget of the job or the process has nothing left, or if a budget cannot be read.
It stays false without a budget.

**Available** is false without Super Initialize, with `SUPER_DISABLED=true` and if the extension is excluded. All counts
are zero then, and the activity never fails.

The result contains no prompt, answer, address or display name.

## Go on without AI

With **Fail if a budget is used up** the activity throws `Super.Extensions.AiBudgetExceededException`. Catch it in a **Try
Catch** around the AI step. Its `Budget`, `Limit` and `Used` name the budget, such as `job.calls`. Do not retry the step
in the same job.

A budget can be exceeded by one call, because tokens and cost are known only after a call.

## Minimal XAML

Bind the outputs in Studio to use the result.

```xml
<gov:GetAiUsageSummary FailIfBudgetUsedUp="True"
    xmlns:gov="clr-namespace:Super.Governance.Activities;assembly=Super.Governance.Activities" />
```

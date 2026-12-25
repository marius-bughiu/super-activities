# Stop using AI when the budget is used up

[Main.xaml](Main.xaml) is a Visual Basic entry workflow without external systems. It handles three
cases. Before each AI step **Get AI Usage Summary** checks the [budget](../../docs/ai-usage.md). When it
is used up, the activity throws `AiBudgetExceededException` and the case continues without AI.

A **Write Line** stands in for the AI step. **Write AI Audit Record** reports the call with its tokens,
so Super can count it.

## Run it

1. Create a test process in Studio with Visual Basic expressions. Install
   `M.Super.Governance.Activities` and `M.Super.Audit.Activities`, and use **Main.xaml** as the entry point.
2. In **Project Settings → Super AI Usage** set **AI budget** to `{"job": {"calls": 2}}`.
3. Run the process. The third case takes the other branch, and `out_WithoutAi` is 1.

The JSON document in the output has 2 calls, 800 input tokens and 100 output tokens. The entry
`job.calls` under `budgets` is used up. Without a budget all three cases use AI.

These counts are estimates by Super and not billing data. The
[tests](../../tests/Super.Governance.Activities.Tests/AiBudgetSampleTests.cs) run both cases without a
Robot. A run in Studio is not verified yet.

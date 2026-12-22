## Placement

Use the first executable position in each XAML entry point and test case.

| Workflow | Position |
| --- | --- |
| Sequence | First child, before log messages and decisions |
| Flowchart | Start step or first activity in the start step's Sequence |
| State Machine | First activity in the initial state's Entry |

**SUPER-001** defaults to Error for a missing, disabled or late initializer.
A matching display name or an initializer inside a conditional branch cannot
satisfy the rule. **SUPER-007** reports declared C# entry points at Info because
there is no XAML placement to check.

The first successful initialization binds the extensions and optional labels
for this workflow instance. Repeating the activity keeps the original selection.
All selected extensions can see supplied labels. Leave **Additional events**
at `None` for ordinary activity monitoring. Extensions that observe workflow
events require the relevant categories as literal selections.

## Minimal XAML

```xml
<super:SuperInitialize
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions" />
```

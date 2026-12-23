## Placement

Use the first executable position in each XAML entry point and test case.

| Workflow | Position |
| --- | --- |
| Sequence | First child, before log messages and decisions |
| Flowchart | Start step or first activity in the start step's Sequence |
| State Machine | First activity in the initial state's Entry |

If using **Load Configuration**, place that one activity immediately before
**Super Initialize** in the same entry Sequence. Supply settings and credentials
to the loader and leave both initializer dictionaries unset.

**SUPER-001** defaults to Error for a missing, disabled or late initializer.
A matching display name or an initializer inside a conditional branch cannot
satisfy the rule. **SUPER-007** reports declared C# entry points at Info because
there is no XAML placement to check.

The first successful initialization binds the extensions and optional labels
for this workflow instance. Repeating the activity keeps the original selection.
All selected extensions can see supplied labels. Leave **Additional events**
at `None` for ordinary activity monitoring. Extensions that observe workflow
events require the relevant categories as literal selections.

## Supply settings from the workflow

Leave both dictionaries unset when the deployment supplies all settings. For
values the workflow already has, bind a dictionary variable to the corresponding
input. Use the full setting key for a direct value. To resolve a reference such as
`asset:Reporting`, use the asset name `Reporting` as the dictionary key.

- **Configuration** accepts text. For example, use the key
  `Super.AppInsights.EventName` to supply a non-secret event name.
- **Credentials** accepts `SecureString` values such as the password output of
  Get Credential. Keep credentials out of literal expressions, labels, project
  settings and log messages.

Use deployment variables when inserting a credential lookup before initialization
would violate **SUPER-001**. A process environment variable for the same key takes
precedence. Super excludes the initializer's inputs and their expressions from
argument capture. Review how the workflow handles those values in other steps.

## Continue the trace of a caller

The job continues the first valid W3C `traceparent` from these places:

1. **Trace parent**, with **Trace state** if the caller sent one
2. The arguments `in_TraceParent` and `in_TraceState` of this workflow
3. The variables `TRACEPARENT` and `TRACESTATE` of the job, with Robot 25.10 or later

Without one, the trace ID is the job key without hyphens. A malformed value is ignored
and logs one `SUPER-D022` warning without the value. To pass the trace on, use
[Inject Trace Context](InjectTraceContext.md).

## Minimal XAML

```xml
<super:SuperInitialize
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions" />
```
